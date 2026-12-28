using System.Net.Http;
using System.Text.RegularExpressions;
using OficinaDiag.Cloud;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;

namespace OficinaDiag.Install;

public enum CorujaUpdateOutcome
{
    Updated, UpToDate, NotInstalled, Unreadable, NoNetwork, ServerFailed, DownloadFailed, InstallFailed, NotConfirmed, Declined,
}

/// <summary>A versão é a que se leu no telemóvel no fim.</summary>
public sealed record CorujaUpdateResult(CorujaUpdateOutcome Outcome, string Version = "");

/// <summary>A Coruja que está num telemóvel. <paramref name="HasUpdate"/> é null quando o servidor não respondeu.</summary>
public sealed record CorujaFound(string Version, bool Active, bool? HasUpdate);

/// <summary>
/// «Atualiza a Coruja»: a versão nova entra por cima, com os contactos e as
/// definições no sítio. Só conta como feita depois de lida no telemóvel.
/// </summary>
public static class CorujaUpdate
{
    // O certificado público com que a Coruja é assinada. Um ficheiro de outro
    // autor é recusado aqui, mesmo que o servidor o mandasse instalar.
    private const string SignerSha256 = "583fa3c418c79c4b810c0bbc71295819c36877dbfb524b5ff1ed22bdc4e2ee0e";
    private const string Package = CorujaCleanup.CorujaPackage;

    public static RecipeArtifactEntry Artifact(AppUpdate update) => new("coruja-apk", update.Url,
        update.VersionCode.ToString(System.Globalization.CultureInfo.InvariantCulture), update.Sha256, SignerSha256);

    private sealed record Seen(CorujaUpdateOutcome? Stop, string Version = "", bool Active = false, AppUpdate? Update = null);

    /// <summary>Só lê: null quando não há Coruja ou não se conseguiu ler.</summary>
    public static async Task<CorujaFound?> FindAsync(
        Func<DeviceCommand, int, CancellationToken, Task<DeviceExecResult>> execute,
        Func<string, CancellationToken, Task<AppUpdateCheck>> check, CancellationToken ct)
    {
        var seen = await LookAsync(execute, check, ct);
        return seen.Version == "" ? null : new(seen.Version, seen.Active,
            seen.Update is not null ? true : seen.Stop == CorujaUpdateOutcome.UpToDate ? false : null);
    }

    private static async Task<Seen> LookAsync(
        Func<DeviceCommand, int, CancellationToken, Task<DeviceExecResult>> execute,
        Func<string, CancellationToken, Task<AppUpdateCheck>> check, CancellationToken ct)
    {
        var package = await execute(AdbCommands.DumpsysPackage(Package), 10000, ct);
        if (!package.ExitOk) return new(CorujaUpdateOutcome.Unreadable);
        if (!Installed(package)) return new(CorujaUpdateOutcome.NotInstalled);
        var version = CorujaCompletionBuilder.ParseVersionName(package.Output) ?? "";
        var active = IsOwner(await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct));
        var file = await execute(AdbCommands.PackageFileHash(Package), 30000, ct);
        var hash = Regex.Match(file.Output ?? "", @"\A\s*([0-9a-f]{64})\b");
        if (!file.ExitOk || !hash.Success) return new(CorujaUpdateOutcome.Unreadable, version, active);

        var found = await check(hash.Groups[1].Value, ct);
        CorujaUpdateOutcome? stop = found switch
        {
            { Ok: false, ErrorCode: "network" } => CorujaUpdateOutcome.NoNetwork,
            { Ok: false } => CorujaUpdateOutcome.ServerFailed,
            { Update: null } => CorujaUpdateOutcome.UpToDate,
            _ => null,
        };
        return new(stop, version, active, found.Ok ? found.Update : null);
    }

    /// <param name="confirm">Pergunta antes de instalar. Null quando a pessoa já mandou atualizar.</param>
    public static async Task<CorujaUpdateResult> RunAsync(
        Func<DeviceCommand, int, CancellationToken, Task<DeviceExecResult>> execute,
        Func<string, CancellationToken, Task<AppUpdateCheck>> check,
        Func<AppUpdate, CancellationToken, Task<string>> download,
        Action<string> step,
        Func<CancellationToken, Task<bool>>? confirm,
        CancellationToken ct)
    {
        step("agent.step.update.check");
        var seen = await LookAsync(execute, check, ct);
        if (seen.Stop is { } stop) return new(stop, stop == CorujaUpdateOutcome.UpToDate ? seen.Version : "");
        var update = seen.Update!;

        if (confirm is not null && !await confirm(ct)) return new(CorujaUpdateOutcome.Declined);

        step("agent.step.update.download");
        string path;
        try
        {
            path = await download(update, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or System.IO.IOException or ArtifactStoreException or OperationCanceledException)
        {
            // O erro completo pode trazer o endereço: fica só o tipo.
            OficinaDiag.Log.AppLog.Write("coruja: descarga da atualização falhou (" + ex.GetType().Name + ")");
            return new(CorujaUpdateOutcome.DownloadFailed);
        }

        step("agent.step.update.install");
        var installed = await execute(AdbCommands.Install(path), 180000, ct);
        var after = await execute(AdbCommands.DumpsysPackage(Package), 10000, ct);
        // Quem diz se entrou é a leitura: o adb pode falhar depois de instalar.
        if (!after.ExitOk || !Installed(after)) return new(CorujaUpdateOutcome.NotConfirmed);
        if (VersionCode(after) != update.VersionCode)
            return new(installed.ExitOk ? CorujaUpdateOutcome.NotConfirmed : CorujaUpdateOutcome.InstallFailed);
        if (seen.Active && !IsOwner(await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct)))
            return new(CorujaUpdateOutcome.NotConfirmed);
        return new(CorujaUpdateOutcome.Updated, CorujaCompletionBuilder.ParseVersionName(after.Output) ?? "");
    }

    private static bool Installed(DeviceExecResult dump) =>
        (dump.Output ?? "").Contains("Package [" + Package + "]", StringComparison.Ordinal);

    private static bool IsOwner(DeviceExecResult policy) =>
        CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") == Package;

    internal static int? VersionCode(DeviceExecResult dump)
    {
        var match = Regex.Match(dump.Output ?? "", @"versionCode=(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }
}
