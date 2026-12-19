using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Install;

public sealed record CorujaInstallPrecheck(
    bool Ok,
    int? Sdk,
    bool OwnerAlreadyActive,
    string? ErrorKey,
    string Detail)
{
    public static CorujaInstallPrecheck Blocked(string key, string detail, int? sdk = null, bool owner = false) =>
        new(false, sdk, owner, key, detail);
}

public static class CorujaInstallPrechecks
{
    public const string CorujaPackage = CorujaCleanup.CorujaPackage;

    public static async Task<CorujaInstallPrecheck> RunAsync(
        DeviceExec exec,
        string serial,
        CancellationToken ct = default)
    {
        var sdkResult = await exec.ExecuteAsync(serial, AdbCommands.GetProp("ro.build.version.sdk"), 10000, ct);
        var sdk = ParseSdk(sdkResult.Output);
        if (sdk is null)
            return CorujaInstallPrecheck.Blocked("coruja.precheck.sdkunknown", sdkResult.Output ?? "");
        if (sdk < 28)
            return CorujaInstallPrecheck.Blocked("coruja.precheck.sdkold", sdk.Value.ToString(), sdk);

        var characteristics = await exec.ExecuteAsync(serial, AdbCommands.GetProp("ro.build.characteristics"), 10000, ct);
        var features = await exec.ExecuteAsync(serial, AdbCommands.PmListFeatures(), 10000, ct);
        var deviceText = ((characteristics.Output ?? "") + "\n" + (features.Output ?? "")).ToLowerInvariant();
        if (deviceText.Contains("android.hardware.type.television", StringComparison.Ordinal)
            || deviceText.Contains("android.software.leanback", StringComparison.Ordinal)
            || deviceText.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(p => p.Trim() == "tv"))
            return CorujaInstallPrecheck.Blocked("coruja.precheck.tvbox", "android tv/box", sdk);

        var ownerResult = await exec.ExecuteAsync(serial, AdbCommands.DumpsysDevicePolicy(), 10000, ct);
        var ownerPackage = ParseDeviceOwnerPackage(ownerResult.Output ?? "");
        if (ownerPackage is not null && ownerPackage != CorujaPackage)
            return CorujaInstallPrecheck.Blocked("coruja.precheck.otherowner", ownerPackage, sdk);

        var accountsResult = await exec.ExecuteAsync(serial, AdbCommands.DumpsysAccount(), 10000, ct);
        var accounts = ParseAccountsCount(accountsResult.Output ?? "");
        // CR-3, provado em Samsung reais: nos Samsung o dumpsys NÃO mostra as
        // contas vivas — só histórico e serviços. Bloquear quando a leitura é
        // ilegível tornava a instalação impossível em Samsung; confiar nela
        // como «sem contas» seria ainda pior. Só há bloqueio com prova
        // positiva (o formato AOSP «Accounts: N» com N > 0); o portão real é
        // o próprio dpm, que falha antes de escrever se houver contas.
        if (accounts > 0)
            return CorujaInstallPrecheck.Blocked("coruja.precheck.accounts", accounts.Value.ToString(), sdk,
                ownerPackage == CorujaPackage);

        return new CorujaInstallPrecheck(true, sdk, ownerPackage == CorujaPackage, null, "");
    }

    internal static int? ParseSdk(string? output)
    {
        if (output is null) return null;
        var match = Regex.Match(output, @"\d+");
        return match.Success && int.TryParse(match.Value, out var sdk) ? sdk : null;
    }

    internal static int? ParseAccountsCount(string output)
    {
        var match = Regex.Match(output, @"Accounts:\s*(\d+)", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var count) ? count : null;
    }

    internal static string? ParseDeviceOwnerPackage(string dumpsysDevicePolicy)
    {
        var ownerIndex = dumpsysDevicePolicy.IndexOf("Device Owner", StringComparison.OrdinalIgnoreCase);
        if (ownerIndex < 0) return null;
        var window = dumpsysDevicePolicy[ownerIndex..Math.Min(dumpsysDevicePolicy.Length, ownerIndex + 1500)];
        var match = Regex.Match(window, @"admin=ComponentInfo\{([^/}]+)/");
        return match.Success && DeviceValidation.IsValidPackageName(match.Groups[1].Value)
            ? match.Groups[1].Value
            : null;
    }
}
