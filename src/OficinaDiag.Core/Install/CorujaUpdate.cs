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
        var before = await execute(AdbCommands.DumpsysPackage(Package), 10000, ct);
        if (!before.ExitOk) return new(CorujaUpdateOutcome.Unreadable);
        if (!Installed(before)) return new(CorujaUpdateOutcome.NotInstalled);
        var policy = await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct);
        var wasOwner = IsOwner(policy);
        var file = await execute(AdbCommands.PackageFileHash(Package), 30000, ct);
        var hash = Regex.Match(file.Output ?? "", @"\A\s*([0-9a-f]{64})\b");
        if (!file.ExitOk || !hash.Success) return new(CorujaUpdateOutcome.Unreadable);

        var found = await check(hash.Groups[1].Value, ct);
        if (!found.Ok)
            return new(found.ErrorCode == "network" ? CorujaUpdateOutcome.NoNetwork : CorujaUpdateOutcome.ServerFailed);
        if (found.Update is not { } update)
            return new(CorujaUpdateOutcome.UpToDate, CorujaCompletionBuilder.ParseVersionName(before.Output) ?? "");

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
        if (wasOwner && !IsOwner(await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct)))
            return new(CorujaUpdateOutcome.NotConfirmed);
        return new(CorujaUpdateOutcome.Updated, CorujaCompletionBuilder.ParseVersionName(after.Output) ?? "");
    }

    private static bool Installed(DeviceExecResult dump) =>
        (dump.Output ?? "").Contains("Package [" + Package + "]", StringComparison.Ordinal);

    private static bool IsOwner(DeviceExecResult policy) =>
        CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") == Package;

    private static int? VersionCode(DeviceExecResult dump)
    {
        var match = Regex.Match(dump.Output ?? "", @"versionCode=(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }
}
