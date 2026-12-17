namespace OficinaDiag.Devices.Exec;

/// <summary>Comandos iOS tipados para os utilitários libimobiledevice empacotados.</summary>
public static class IosCommands
{
    private static IReadOnlyDictionary<string, string?> Audit(params (string Key, string? Value)[] fields) =>
        fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    private static string Token(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            value.Any(c => !char.IsLetterOrDigit(c)))
            throw new ArgumentException("Identificador iOS inválido.", name);
        return value;
    }

    private static string BundleId(string bundleId)
    {
        if (!DeviceValidation.IsValidIosBundleId(bundleId))
            throw new ArgumentException("Bundle ID inválido.", nameof(bundleId));
        return bundleId;
    }

    /// <summary>idevicediagnostics ioreg -k &lt;entry&gt;.</summary>
    public static DeviceCommand DiagnosticsIoregEntry(string entry)
    {
        entry = Token(entry, nameof(entry));
        return new DeviceCommand(
            "ios.diagnostics.ioreg-entry",
            DeviceRisk.Leitura,
            DeviceCommandTool.IdeviceDiagnostics,
            ["-u", DeviceCommand.Target(), "ioregentry", entry],
            Audit(("entry", entry)));
    }

    /// <summary>idevicediagnostics mobilegestalt &lt;keys...&gt;.</summary>
    public static DeviceCommand DiagnosticsMobileGestalt(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0 || keys.Count > 32)
            throw new ArgumentException("É preciso 1 a 32 chaves MobileGestalt.", nameof(keys));
        var safeKeys = keys.Select(k => Token(k, nameof(keys))).ToArray();
        var args = new List<string> { "-u", DeviceCommand.Target(), "mobilegestalt" };
        args.AddRange(safeKeys);
        return new DeviceCommand(
            "ios.diagnostics.mobilegestalt",
            DeviceRisk.Leitura,
            DeviceCommandTool.IdeviceDiagnostics,
            args,
            Audit(("keys", string.Join(",", safeKeys))));
    }

    internal static DeviceCommand CrashReportCopy(string localDirectory)
    {
        localDirectory = DeviceValidation.RequireLocalPath(localDirectory);
        return new DeviceCommand(
            "ios.crashreport.copy",
            DeviceRisk.Leitura,
            DeviceCommandTool.IdeviceCrashReport,
            ["-e", "-k", "-u", DeviceCommand.Target(), localDirectory],
            Audit(("localDirectory", localDirectory)));
    }

    public static DeviceCommand InstallerList() =>
        new(
            "ios.installer.list",
            DeviceRisk.Leitura,
            DeviceCommandTool.IdeviceInstaller,
            ["-u", DeviceCommand.Target(), "-l", "-o", "list_all,xml"],
            new Dictionary<string, string?>(),
            useUtf8Output: true);

    internal static DeviceCommand InstallerUninstall(string bundleId)
    {
        bundleId = BundleId(bundleId);
        return new DeviceCommand(
            "ios.installer.uninstall",
            DeviceRisk.Destrutivo,
            DeviceCommandTool.IdeviceInstaller,
            ["-u", DeviceCommand.Target(), "-U", bundleId],
            Audit(("bundleId", bundleId)),
            useUtf8Output: true);
    }
}
