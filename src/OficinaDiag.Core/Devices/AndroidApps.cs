using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Devices;

public enum AndroidAppKind { User, System }
public enum AndroidAppState { Enabled, Disabled, Uninstalled }
public enum AndroidAppActionKind { Uninstall, Disable, Enable, Restore, ForceStop }

public sealed record AndroidAppActionResult(
    bool Ok,
    DeviceAction Action,
    DeviceAction? Undo,
    string? Output,
    string? Error);

public sealed record AndroidAppEntry
{
    public required string PackageName { get; init; }
    public string? InstallerPackageName { get; init; }
    public AndroidAppKind Kind { get; init; }
    public AndroidAppState State { get; init; }
    /// <summary>"critical" | "launcher" | "invalid" — null = ações permitidas.</summary>
    public string? ProtectionReason { get; init; }
    public IReadOnlyList<DeviceAction> Actions { get; init; } = [];
}

public sealed record AndroidAppInventory
{
    public required IReadOnlyList<AndroidAppEntry> Apps { get; init; }
    public string? HomePackage { get; init; }
    public string? Error { get; init; }
}

internal static class AndroidAppParsing
{
    private static readonly Regex PackageNamePattern = new(
        @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*$", RegexOptions.Compiled);
    private static readonly Regex InstallerPattern = new(
        @"installer=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex HomePattern = new(
        @"^([A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)*)/", RegexOptions.Compiled);

    internal static bool IsValidPackageName(string? package) =>
        package is { Length: > 0 and <= 200 } && PackageNamePattern.IsMatch(package);

    /// <summary>
    /// `pm list packages -f -i` imprime `package:/data/app/…=com.foo installer=com.bar`.
    /// O path pode ter `=` (padding base64), por isso o nome é o que segue ao ÚLTIMO
    /// `=` do primeiro token — nunca o primeiro.
    /// </summary>
    internal static List<(string Package, string? Installer)> ParsePackageLines(string? output)
    {
        var found = new List<(string, string?)>();
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("package:", StringComparison.Ordinal)) continue;
            var rest = line["package:".Length..].TrimStart();
            var end = rest.IndexOfAny([' ', '\t']);
            var token = end < 0 ? rest : rest[..end];
            var package = token.Contains('=', StringComparison.Ordinal)
                ? token[(token.LastIndexOf('=') + 1)..]
                : token;
            if (!IsValidPackageName(package)) continue;

            string? installer = null;
            var im = InstallerPattern.Match(rest);
            if (im.Success && !string.Equals(im.Groups[1].Value, "null", StringComparison.Ordinal))
                installer = im.Groups[1].Value;
            found.Add((package, installer));
        }
        return found;
    }

    internal static string? ParseHomePackage(string? output)
    {
        if (output is null) return null;
        string? fallback = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.Contains('=')) continue;
            var m = HomePattern.Match(line);
            if (m.Success) return m.Groups[1].Value;
            if (IsValidPackageName(line)) fallback ??= line;
        }
        return fallback;
    }
}

internal static class AndroidAppRules
{
    internal static string? ProtectionReason(string packageName, string? homePackage)
    {
        if (!AndroidAppParsing.IsValidPackageName(packageName)) return "invalid";
        if (AndroidProtectedPackages.IsCritical(packageName)) return "critical";
        if (homePackage is not null
            && string.Equals(packageName, homePackage, StringComparison.OrdinalIgnoreCase))
            return "launcher";
        return null;
    }

    internal static IReadOnlyList<DeviceAction> ActionsFor(
        AndroidAppEntry entry, string? homePackage, int? sdk)
    {
        if (ProtectionReason(entry.PackageName, homePackage) is not null) return [];
        var p = entry.PackageName;
        var actions = new List<DeviceAction>();
        if (entry.State == AndroidAppState.Enabled)
        {
            if (entry.Kind == AndroidAppKind.User)
            {
                actions.Add(Action(AndroidAppActionKind.Uninstall, p));
                actions.Add(Action(AndroidAppActionKind.ForceStop, p));
            }
            else
            {
                actions.Add(Action(AndroidAppActionKind.Disable, p, AndroidAppActionKind.Enable));
                actions.Add(Action(AndroidAppActionKind.ForceStop, p));
            }
        }
        else if (entry.State == AndroidAppState.Disabled)
        {
            actions.Add(Action(AndroidAppActionKind.Enable, p, AndroidAppActionKind.Disable));
        }
        else if (entry.Kind == AndroidAppKind.System && sdk is >= 26)
        {
            actions.Add(Action(AndroidAppActionKind.Restore, p, AndroidAppActionKind.Uninstall));
        }
        return actions;
    }

    private static DeviceAction Action(
        AndroidAppActionKind kind, string packageName, AndroidAppActionKind? undoKind = null)
    {
        var undo = undoKind is { } uk
            ? Create(uk, packageName)
            : null;
        return Create(kind, packageName, undo);
    }

    private static DeviceAction Create(
        AndroidAppActionKind kind, string packageName, DeviceAction? undo = null)
    {
        var command = CommandFor(kind, packageName);
        return new DeviceAction(
            IdFor(kind),
            command.Risk,
            command,
            Verificar: null,
            Desfazer: undo,
            ChaveTextoConfirmacao: $"apps.confirm.{kind.ToString().ToLowerInvariant()}");
    }

    internal static string IdFor(AndroidAppActionKind kind) => kind switch
    {
        AndroidAppActionKind.Uninstall => "android.app.uninstall",
        AndroidAppActionKind.Disable => "android.app.disable",
        AndroidAppActionKind.Enable => "android.app.enable",
        AndroidAppActionKind.Restore => "android.app.restore",
        AndroidAppActionKind.ForceStop => "android.app.force-stop",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    internal static AndroidAppActionKind? KindOf(DeviceAction action) => action.Id switch
    {
        "android.app.uninstall" => AndroidAppActionKind.Uninstall,
        "android.app.disable" => AndroidAppActionKind.Disable,
        "android.app.enable" => AndroidAppActionKind.Enable,
        "android.app.restore" => AndroidAppActionKind.Restore,
        "android.app.force-stop" => AndroidAppActionKind.ForceStop,
        _ => null,
    };

    internal static string? PackageOf(DeviceAction action) =>
        action.Comando.AuditArguments.TryGetValue("package", out var package) ? package : null;

    internal static DeviceCommand CommandFor(AndroidAppActionKind kind, string packageName) => kind switch
    {
        AndroidAppActionKind.Uninstall => AdbCommands.Uninstall(packageName, keepData: true),
        AndroidAppActionKind.Disable => AdbCommands.DisableUser(packageName),
        AndroidAppActionKind.Enable => AdbCommands.Enable(packageName),
        AndroidAppActionKind.Restore => AdbCommands.InstallExisting(packageName),
        AndroidAppActionKind.ForceStop => AdbCommands.ForceStop(packageName),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static bool SameCommand(DeviceCommand actual, DeviceCommand expected) =>
        actual.Id == expected.Id && actual.Arguments.SequenceEqual(expected.Arguments);

    /// <summary>Revalida na execução — a UI não pode passar uma ação arbitrária.</summary>
    internal static string? Validate(DeviceAction action, string? homePackage)
    {
        if (KindOf(action) is not { } kind) return "invalid";
        var package = PackageOf(action);
        if (!AndroidAppParsing.IsValidPackageName(package)) return "invalid";
        if (ProtectionReason(package!, homePackage) is not null) return "protected";
        if (!SameCommand(action.Comando, CommandFor(kind, package!))) return "invalid";
        if (action.Desfazer is not null && KindOf(action.Desfazer) is null) return "invalid";
        return null;
    }
}

/// <summary>
/// Inventário e ações de pacotes Android via adb. A execução real fica numa
/// seam injetável para os testes provarem o fluxo sem telefone.
/// </summary>
public sealed class AndroidAppManager
{
    private readonly DeviceExec _exec;
    private readonly Func<string, DeviceCommand, int, CancellationToken, Task<string?>>? _shell;

    public AndroidAppManager(string adbPath) : this(new DeviceExec(adbPath), null) { }

    internal AndroidAppManager(
        DeviceExec exec,
        Func<string, DeviceCommand, int, CancellationToken, Task<string?>>? shell)
    {
        _exec = exec;
        _shell = shell;
    }

    private static readonly DeviceCommand[] HomeCommands =
    [
        AdbCommands.ResolveHomeActivity(useCmdPackage: true),
        AdbCommands.ResolveHomeActivity(useCmdPackage: false),
    ];

    public async Task<AndroidAppInventory> ListAsync(string serial, CancellationToken ct = default)
    {
        var user = await ShellAsync(serial, AdbCommands.ListPackages(userOnly: true, includeInstaller: true, includeApkPath: true), 20000, ct);
        var system = await ShellAsync(serial, AdbCommands.ListPackages(systemOnly: true, includeInstaller: true, includeApkPath: true), 20000, ct);
        var disabledOut = await ShellAsync(serial, AdbCommands.ListPackages(disabledOnly: true, includeInstaller: true, includeApkPath: true), 20000, ct);
        var systemAllOut = await ShellAsync(serial, AdbCommands.ListPackages(systemOnly: true, includeUninstalled: true, includeInstaller: true, includeApkPath: true), 30000, ct);
        var homeOut = await ResolveHomeAsync(serial, ct);
        var sdkOut = await ShellAsync(serial, AdbCommands.GetProp("ro.build.version.sdk"), 5000, ct);
        // Sem uma destas listas o inventário fica parcial: um `-s` em falta faria
        // todos os apps de sistema parecerem removidos, e sem launcher não há
        // proteção para o pacote que não se pode tocar.
        if (user is null || system is null || disabledOut is null
            || systemAllOut is null || homeOut is null)
            return new AndroidAppInventory { Apps = [], Error = "adb" };
        var home = AndroidAppParsing.ParseHomePackage(homeOut);
        if (home is null)
            return new AndroidAppInventory { Apps = [], Error = "adb" };
        var sdk = int.TryParse(sdkOut?.Trim(), out var parsedSdk) ? parsedSdk : (int?)null;

        var disabled = new HashSet<string>(
            AndroidAppParsing.ParsePackageLines(disabledOut).Select(p => p.Package),
            StringComparer.OrdinalIgnoreCase);
        var systemAll = AndroidAppParsing.ParsePackageLines(systemAllOut);
        var systemAllNames = new HashSet<string>(systemAll.Select(p => p.Package),
            StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, AndroidAppEntry>(StringComparer.OrdinalIgnoreCase);
        void AddRange(string? output, AndroidAppKind kind)
        {
            foreach (var (package, installer) in AndroidAppParsing.ParsePackageLines(output))
            {
                if (map.ContainsKey(package)) continue;
                map[package] = new AndroidAppEntry
                {
                    PackageName = package,
                    InstallerPackageName = installer,
                    Kind = kind,
                    State = disabled.Contains(package)
                        ? AndroidAppState.Disabled : AndroidAppState.Enabled,
                };
            }
        }
        AddRange(user, AndroidAppKind.User);
        AddRange(system, AndroidAppKind.System);

        // `-d` pode trazer pacotes que as listas por omissão escondem.
        foreach (var (package, installer) in AndroidAppParsing.ParsePackageLines(disabledOut))
        {
            if (map.ContainsKey(package)) continue;
            map[package] = new AndroidAppEntry
            {
                PackageName = package,
                InstallerPackageName = installer,
                Kind = systemAllNames.Contains(package) ? AndroidAppKind.System : AndroidAppKind.User,
                State = AndroidAppState.Disabled,
            };
        }

        // `-u` inclui pacotes de sistema desinstalados para o utilizador 0 — são
        // os que `install-existing` repõe.
        foreach (var (package, installer) in systemAll)
        {
            if (map.ContainsKey(package) || disabled.Contains(package)) continue;
            map[package] = new AndroidAppEntry
            {
                PackageName = package,
                InstallerPackageName = installer,
                Kind = AndroidAppKind.System,
                State = AndroidAppState.Uninstalled,
            };
        }

        var apps = map.Values
            .Select(e => e with
            {
                ProtectionReason = AndroidAppRules.ProtectionReason(e.PackageName, home),
                Actions = AndroidAppRules.ActionsFor(e, home, sdk),
            })
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.State)
            .ThenBy(e => e.PackageName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new AndroidAppInventory { Apps = apps, HomePackage = home };
    }

    public async Task<AndroidAppActionResult> RunAsync(
        string serial, DeviceAction action, string? homePackage = null,
        CancellationToken ct = default)
    {
        if (AndroidAppRules.Validate(action, homePackage) is { } invalid)
            return new AndroidAppActionResult(false, action, null, null, invalid);

        var output = await ShellAsync(serial, action.Comando, 20000, ct,
            allowNonZero: true, undo: action.Desfazer?.ToAuditUndo());
        if (output is null)
            return new AndroidAppActionResult(false, action, null, null, "adb");

        var text = output.Trim();
        var failed = text.Contains("Failure", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Unknown command", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Error:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Unknown package", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not installed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
            || text.Contains("SecurityException", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Exception", StringComparison.OrdinalIgnoreCase);
        var ok = !failed && (AndroidAppRules.KindOf(action) == AndroidAppActionKind.ForceStop || text.Length > 0);
        return new AndroidAppActionResult(ok, action, action.Desfazer, output,
            ok ? null : text.Length > 0 ? text : "sem resposta do adb");
    }

    private async Task<string?> ResolveHomeAsync(string serial, CancellationToken ct)
    {
        string? last = null;
        foreach (var command in HomeCommands)
        {
            var output = await ShellAsync(serial, command, 10000, ct);
            if (AndroidAppParsing.ParseHomePackage(output) is not null) return output;
            last ??= output;
        }
        return last;
    }

    private Task<string?> ShellAsync(
        string serial, DeviceCommand command, int timeoutMs, CancellationToken ct,
        bool allowNonZero = false, DeviceAuditUndo? undo = null) =>
        _shell?.Invoke(serial, command, timeoutMs, ct)
        ?? AdbShellAsync(serial, command, timeoutMs, ct, allowNonZero, undo);

    private async Task<string?> AdbShellAsync(
        string serial, DeviceCommand command, int timeoutMs, CancellationToken ct,
        bool allowNonZero = false, DeviceAuditUndo? undo = null)
    {
        var result = await _exec.ExecuteAsync(serial, command, timeoutMs, ct, undo);
        if (result.Cancelled || result.TimedOut || result.StandardOutput is null)
            return null;
        var error = result.StandardError;
        if (error.Contains("adb: error", StringComparison.OrdinalIgnoreCase)
            || error.Contains("error: device", StringComparison.OrdinalIgnoreCase))
            return null;
        if (result.ExitCode != 0)
        {
            if (!allowNonZero) return null;
            if (string.IsNullOrWhiteSpace(result.StandardOutput))
                return string.IsNullOrWhiteSpace(error) ? null : error;
            return result.StandardOutput;
        }
        return result.StandardOutput;
    }
}
