using System.Text;
using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Install;

public sealed record CorujaCleanupInventory(
    IReadOnlyList<string> FactoryRemovals,
    IReadOnlyList<string> FreshUserRemovals,
    IReadOnlyList<string> UserCopiesKept,
    IReadOnlyList<string> ProtectedInList,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> UntouchedLauncherApps,
    IReadOnlyList<string> DynamicProtections);

public sealed record CorujaCleanupMeasurements(long? RamFreeKb, long? DataFreeKb, long? Processes);

public sealed record CorujaCleanupResult(
    bool Success,
    string Output,
    int Removed,
    int Disabled,
    int Failed,
    string? RegistryPath,
    CorujaCleanupMeasurements Before,
    CorujaCleanupMeasurements After,
    bool RolesRecovered = true);

public static class CorujaCleanup
{
    public const string CorujaPackage = "pt.oficinaos.coruja";

    public static readonly IReadOnlyList<string> RemovalList =
    [
        "com.facebook.katana",
        "com.facebook.orca",
        "com.facebook.system",
        "com.facebook.appmanager",
        "com.facebook.services",
        "com.instagram.android",
        "com.zhiliaoapp.musically",
        "com.twitter.android",
        "com.snapchat.android",
        "com.pinterest",
        "com.linkedin.android",
        "com.microsoft.office.word",
        "com.microsoft.office.excel",
        "com.microsoft.office.powerpoint",
        "com.microsoft.office.outlook",
        "com.microsoft.teams",
        "com.microsoft.office.officehubrow",
        "com.netflix.mediaclient",
        "com.netflix.partner.activation",
        "com.spotify.music",
        "com.google.android.apps.youtube.music",
        "com.google.android.videos",
        "com.google.android.apps.books",
        "com.google.android.play.games",
        "com.google.android.apps.podcasts",
        "com.samsung.android.game.gamehome",
        "com.samsung.android.game.gametools",
        "com.king.candycrushsaga",
        "com.king.candycrushsodasaga",
        "com.playtika.slotomania",
        "com.sec.android.app.samsungapps",
        "com.xiaomi.mipicks",
        "com.heytap.market",
        "com.bbk.appstore",
        "com.huawei.appmarket",
        "com.samsung.android.bixby.agent",
        "com.samsung.android.bixby.service",
        "com.samsung.android.bixby.wakeup",
        "com.samsung.android.app.settings.bixby",
        "com.miui.voiceassist",
        "com.amazon.mShop.android.shopping",
        "com.booking",
        "com.ebay.mobile",
        "com.samsung.android.app.reminder",
    ];

    private static readonly HashSet<string> ExactProtections = new(StringComparer.Ordinal)
    {
        "android",
        "com.android.systemui",
        "com.android.settings",
        "com.android.shell",
        "com.android.packageinstaller",
        "com.google.android.packageinstaller",
        "com.android.permissioncontroller",
        "com.google.android.permissioncontroller",
        "com.android.phone",
        "com.android.server.telecom",
        "com.android.mms.service",
        "com.android.providers.telephony",
        "com.android.providers.contacts",
        "com.android.providers.calendar",
        "com.android.providers.media",
        "com.android.providers.media.module",
        "com.android.providers.downloads",
        "com.android.providers.downloads.ui",
        "com.android.providers.settings",
        "com.android.bluetooth",
        "com.google.android.gms",
        "com.google.android.gsf",
        "com.google.android.webview",
        "com.android.webview",
        "com.google.android.trichromelibrary",
        "com.android.trichromelibrary",
        CorujaPackage,
        "com.whatsapp",
        "com.whatsapp.w4b",
    };

    public delegate Task<DeviceExecResult> CommandExecutor(DeviceCommand command, int timeoutMs, CancellationToken ct);

    public static async Task<CorujaCleanupInventory> SimulateAsync(
        CommandExecutor execute, bool ownerCreatedInThisRun, CancellationToken ct = default)
    {
        var system = await ReadPackagesAsync(execute, AdbCommands.ListPackages(systemOnly: true, userZero: true), ct);
        var all = await ReadPackagesAsync(execute, AdbCommands.ListPackages(userZero: true), ct);
        var user = await ReadPackagesAsync(execute, AdbCommands.ListPackages(userOnly: true, userZero: true), ct);
        if (system.Count == 0 || all.Count == 0)
            throw new InvalidOperationException("não consegui listar os pacotes do telemóvel");

        var dynamicProtections = await ReadDynamicProtectionsAsync(execute, ct);
        bool Protected(string package) => IsProtected(package, dynamicProtections);

        var factoryRemovals = new List<string>();
        var freshUserRemovals = new List<string>();
        var userCopiesKept = new List<string>();
        var protectedInList = new List<string>();
        var missing = new List<string>();
        foreach (var package in RemovalList)
        {
            if (Protected(package))
            {
                protectedInList.Add(package);
                continue;
            }
            if (!all.Contains(package))
            {
                missing.Add(package);
                continue;
            }
            if (system.Contains(package))
            {
                factoryRemovals.Add(package);
                continue;
            }
            if (user.Contains(package) && ownerCreatedInThisRun)
                freshUserRemovals.Add(package);
            else
                userCopiesKept.Add(package);
        }

        var launcherPackages = ParsePackageNames(
            (await execute(AdbCommands.QueryLauncherActivities(), 10000, ct)).Output ?? "", componentLines: true);
        var untouched = system
            .Where(package => !Protected(package) && !RemovalList.Contains(package, StringComparer.Ordinal))
            .Where(package => launcherPackages.Count == 0 || launcherPackages.Contains(package))
            .Order(StringComparer.Ordinal)
            .ToList();

        return new CorujaCleanupInventory(
            factoryRemovals,
            freshUserRemovals,
            userCopiesKept,
            protectedInList,
            missing,
            untouched,
            dynamicProtections.Order(StringComparer.Ordinal).ToList());
    }

    public static async Task<CorujaCleanupResult> ApplyAsync(
        CommandExecutor execute,
        CorujaCleanupInventory inventory,
        string model,
        string? registryDirectory = null,
        CancellationToken ct = default)
    {
        var output = new StringBuilder();
        var before = await MeasureAsync(execute, ct);
        var registryPath = NewRegistryPath(registryDirectory, model);
        var registry = new StringBuilder();
        registry.AppendLine("# Registo de limpeza de fábrica — " + SanitizeModel(model) + " — " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm"));
        var removed = 0;
        var disabled = 0;
        var failed = 0;
        var rolesRecovered = true;
        var stopped = false;

        foreach (var package in inventory.FactoryRemovals)
        {
            var uninstall = await execute(AdbCommands.Uninstall(package, keepData: true), 15000, ct);
            if (IsSuccessText(uninstall.Output))
            {
                removed++;
                registry.AppendLine("removido " + package);
                output.AppendLine("removido " + package);
            }
            else
            {
                var disable = await execute(AdbCommands.DisableUser(package), 15000, ct);
                if (IsDisableSuccessText(disable.Output))
                {
                    disabled++;
                    registry.AppendLine("desativado " + package);
                    output.AppendLine("desativado " + package);
                }
                else
                {
                    failed++;
                    registry.AppendLine("falhou " + package);
                    output.AppendLine("falhou " + package);
                }
            }
            if (await HasCorujaHomeAndDialerAsync(execute, ct)) continue;
            rolesRecovered = false;
            output.AppendLine("papeis-perdidos " + package);
            await execute(AdbCommands.InstallExisting(package), 15000, ct);
            await execute(AdbCommands.Enable(package), 15000, ct);
            if (await HasCorujaHomeAndDialerAsync(execute, ct))
            {
                rolesRecovered = true;
                registry.AppendLine("restaurado " + package);
                output.AppendLine("restaurado " + package);
            }
            stopped = true;
            break;
        }

        if (!stopped)
        {
            foreach (var package in inventory.FreshUserRemovals)
            {
                var uninstall = await execute(AdbCommands.Uninstall(package, keepData: false), 15000, ct);
                if (IsSuccessText(uninstall.Output))
                {
                    removed++;
                    registry.AppendLine("removido-utilizador " + package);
                    output.AppendLine("removido-utilizador " + package);
                }
                else
                {
                    failed++;
                    registry.AppendLine("falhou " + package);
                    output.AppendLine("falhou " + package);
                }
                if (!await HasCorujaHomeAndDialerAsync(execute, ct))
                {
                    rolesRecovered = false;
                    output.AppendLine("papeis-perdidos " + package);
                    stopped = true;
                    break;
                }
            }
        }

        var after = await MeasureAsync(execute, ct);
        var smsOk = await VerifySendSmsAsync(execute, ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(registryPath)!);
            File.WriteAllText(registryPath, registry.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            registryPath = null;
            output.AppendLine("registo-falhou");
        }

        output.AppendLine($"limpeza.removidos={removed}");
        output.AppendLine($"limpeza.desativados={disabled}");
        output.AppendLine($"limpeza.falharam={failed}");
        output.AppendLine($"limpeza.sms={(smsOk ? "ok" : "falhou")}");
        AppendMeasurement(output, "limpeza.ramAntesKb", before.RamFreeKb);
        AppendMeasurement(output, "limpeza.ramDepoisKb", after.RamFreeKb);
        AppendMeasurement(output, "limpeza.espacoAntesKb", before.DataFreeKb);
        AppendMeasurement(output, "limpeza.espacoDepoisKb", after.DataFreeKb);
        AppendMeasurement(output, "limpeza.processosAntes", before.Processes);
        AppendMeasurement(output, "limpeza.processosDepois", after.Processes);
        return new CorujaCleanupResult(
            !stopped && rolesRecovered,
            output.ToString(),
            removed,
            disabled,
            failed,
            registryPath,
            before,
            after,
            rolesRecovered);
    }

    public static async Task<bool> RestoreFromRegistryAsync(
        CommandExecutor execute,
        string registryPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(registryPath)) return false;
        var ok = true;
        foreach (var raw in await File.ReadAllLinesAsync(registryPath, ct))
        {
            var line = raw.Trim();
            if (line.StartsWith('#') || line.Length == 0) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !DeviceValidation.IsValidPackageName(parts[1])) continue;
            if (parts[0] is not ("removido" or "desativado" or "restaurado")) continue;
            var install = await execute(AdbCommands.InstallExisting(parts[1]), 15000, ct);
            var enable = await execute(AdbCommands.Enable(parts[1]), 15000, ct);
            if (!install.ExitOk || !enable.ExitOk) ok = false;
        }
        return ok;
    }

    public static string BuildConfirmationText(CorujaCleanupInventory inventory)
    {
        var text = new StringBuilder();
        text.AppendLine(L10n.F("coruja.cleanup.confirm", inventory.FactoryRemovals.Count + inventory.FreshUserRemovals.Count));
        foreach (var package in inventory.FactoryRemovals)
            text.AppendLine("  - " + package);
        foreach (var package in inventory.FreshUserRemovals)
            text.AppendLine("  - " + package + " " + L10n.T("coruja.cleanup.usercopy"));
        if (inventory.UserCopiesKept.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(L10n.T("coruja.cleanup.kept"));
            foreach (var package in inventory.UserCopiesKept)
                text.AppendLine("  - " + package);
        }
        if (inventory.ProtectedInList.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(L10n.T("coruja.cleanup.protected"));
            foreach (var package in inventory.ProtectedInList)
                text.AppendLine("  - " + package);
        }
        if (inventory.UntouchedLauncherApps.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(L10n.T("coruja.cleanup.untouched"));
            foreach (var package in inventory.UntouchedLauncherApps.Take(30))
                text.AppendLine("  - " + package);
            if (inventory.UntouchedLauncherApps.Count > 30)
                text.AppendLine(L10n.F("coruja.cleanup.more", inventory.UntouchedLauncherApps.Count - 30));
        }
        return text.ToString().TrimEnd();
    }

    private static async Task<HashSet<string>> ReadPackagesAsync(
        CommandExecutor execute, DeviceCommand command, CancellationToken ct)
    {
        var result = await execute(command, 15000, ct);
        if (!result.ExitOk) return [];
        return ParsePackageNames(result.Output ?? "").ToHashSet(StringComparer.Ordinal);
    }

    internal static HashSet<string> ParsePackageNames(string output, bool componentLines = false)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in output.Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("package:", StringComparison.Ordinal))
                line = line["package:".Length..];
            if (componentLines)
            {
                var slash = line.IndexOf('/');
                if (slash <= 0) continue;
                line = line[..slash];
            }
            if (DeviceValidation.IsValidPackageName(line)) result.Add(line);
        }
        return result;
    }

    internal static async Task<HashSet<string>> ReadDynamicProtectionsAsync(CommandExecutor execute, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var webview = await execute(AdbCommands.DumpsysWebViewUpdate(), 10000, ct);
        var provider = ExtractFirstPackage(webview.Output ?? "", "current webview package");
        if (provider is null)
            result.Add("com.android.chrome");
        else
            result.Add(provider);

        var tts = await execute(AdbCommands.SettingsGet("secure", "tts_default_synth"), 10000, ct);
        AddLeadingPackage(result, tts.Output);
        var ime = await execute(AdbCommands.SettingsGet("secure", "default_input_method"), 10000, ct);
        AddLeadingPackage(result, ime.Output);
        var camera = await execute(AdbCommands.ResolveImageCapture(), 10000, ct);
        foreach (var line in (camera.Output ?? "").Replace('\r', '\n').Split('\n'))
        {
            if (!line.Contains('/')) continue;
            AddLeadingPackage(result, line.Trim());
        }
        return result;
    }

    private static void AddLeadingPackage(HashSet<string> result, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var first = text.Trim().Split('/', 2)[0].Trim();
        if (DeviceValidation.IsValidPackageName(first)) result.Add(first);
    }

    private static string? ExtractFirstPackage(string output, string marker)
    {
        var index = output.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var match = Regex.Match(output[index..], @"com\.[A-Za-z0-9_.]+");
        return match.Success && DeviceValidation.IsValidPackageName(match.Value) ? match.Value : null;
    }

    internal static bool IsProtected(string package, HashSet<string> dynamicProtections) =>
        ExactProtections.Contains(package)
        || dynamicProtections.Contains(package)
        || package.Contains("telephony", StringComparison.OrdinalIgnoreCase)
        || package.Contains("telecom", StringComparison.OrdinalIgnoreCase)
        || package.Contains("ims", StringComparison.OrdinalIgnoreCase)
        || package.Contains("carrierconfig", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> HasCorujaHomeAndDialerAsync(CommandExecutor execute, CancellationToken ct)
    {
        var result = await execute(AdbCommands.DumpsysRole(), 10000, ct);
        var cru = (result.StandardOutput ?? "") + "\n" + result.StandardError;
        if (cru.Contains("Can't find service: role", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(result.Output))
        {
            // Android 9 (API 28): o serviço de papéis não existe. O início é a
            // persistent-preferred activity do device owner e não se perde a
            // remover pacotes alheios; a verificação degrada para a prova real
            // de que a Coruja continua instalada e device owner.
            var policy = await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct);
            return (policy.Output ?? "").Contains(CorujaPackage, StringComparison.Ordinal);
        }
        var holders = CorujaRoleParser.Parse(result.Output ?? "");
        return CorujaRoleParser.HasHolder(holders, "android.app.role.HOME", CorujaPackage)
            && CorujaRoleParser.HasHolder(holders, "android.app.role.DIALER", CorujaPackage);
    }

    internal static async Task<CorujaCleanupMeasurements> MeasureAsync(CommandExecutor execute, CancellationToken ct)
    {
        var mem = await execute(AdbCommands.ReadMemInfo(), 10000, ct);
        var df = await execute(AdbCommands.DfData(), 10000, ct);
        var processes = await execute(AdbCommands.CountProcesses(), 10000, ct);
        return new CorujaCleanupMeasurements(
            ParseMemAvailableKb(mem.Output),
            ParseDfAvailableKb(df.Output),
            ParseFirstLong(processes.Output));
    }

    internal static long? ParseMemAvailableKb(string? output)
    {
        if (output is null) return null;
        var match = Regex.Match(output, @"^MemAvailable:\s+(\d+)\s+kB", RegexOptions.Multiline);
        return match.Success && long.TryParse(match.Groups[1].Value, out var value) ? value : null;
    }

    internal static long? ParseDfAvailableKb(string? output)
    {
        if (output is null) return null;
        var lines = output.Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return null;
        var fields = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 4 && long.TryParse(fields[3], out var value) ? value : null;
    }

    private static long? ParseFirstLong(string? output)
    {
        if (output is null) return null;
        var match = Regex.Match(output, @"\d+");
        return match.Success && long.TryParse(match.Value, out var value) ? value : null;
    }

    private static async Task<bool> VerifySendSmsAsync(CommandExecutor execute, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = await execute(AdbCommands.DumpsysPackage(CorujaPackage), 10000, ct);
            if ((result.Output ?? "").Contains("android.permission.SEND_SMS: granted=true", StringComparison.Ordinal))
                return true;
            if (attempt < 4) await Task.Delay(2000, ct);
        }
        return false;
    }

    private static bool IsSuccessText(string? output) =>
        output?.Contains("Success", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsDisableSuccessText(string? output) =>
        output?.Contains("disabled", StringComparison.OrdinalIgnoreCase) == true
        || output?.Contains("success", StringComparison.OrdinalIgnoreCase) == true;

    internal static void AppendMeasurement(StringBuilder output, string key, long? value)
    {
        if (value.HasValue) output.AppendLine(key + "=" + value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string NewRegistryPath(string? directory, string model)
    {
        var root = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OficinaDiag", "limpeza");
        var stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd_HH'h'mm");
        return Path.Combine(root, "limpeza-" + SanitizeModel(model) + "-" + stamp + ".txt");
    }

    private static string SanitizeModel(string model)
    {
        var chars = model.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        var clean = new string(chars);
        return string.IsNullOrWhiteSpace(clean) ? "telefone" : clean;
    }
}

public static class CorujaRoleParser
{
    public static IReadOnlyDictionary<string, HashSet<string>> Parse(string dumpsysRole)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        string? currentRole = null;
        foreach (var raw in dumpsysRole.Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            var roleMatch = Regex.Match(line, @"name=(android\.app\.role\.[A-Z_]+)");
            if (roleMatch.Success)
            {
                currentRole = roleMatch.Groups[1].Value;
                continue;
            }
            if (currentRole is null) continue;
            var holdersMatch = Regex.Match(line, @"holders=([^;\s]+(?:\s*[,;]\s*[^;\s]+)*)");
            if (!holdersMatch.Success) continue;
            var holders = holdersMatch.Groups[1].Value
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(DeviceValidation.IsValidPackageName)
                .ToHashSet(StringComparer.Ordinal);
            result[currentRole] = holders;
            currentRole = null;
        }
        return result;
    }

    public static bool HasHolder(
        IReadOnlyDictionary<string, HashSet<string>> roles,
        string role,
        string package) =>
        roles.TryGetValue(role, out var holders) && holders.Contains(package);
}
