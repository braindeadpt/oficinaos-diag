using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

/// <summary>Ações reversíveis/seguras que o separador Resolver pode pré-selecionar na receita de manutenção.</summary>
public enum ResolverAction
{
    TrimCaches,
    CloseBackgroundApps,
    BatterySaver,
    DisableAnimations,
    ClearSelectedCaches,
    DisableNfc,
}

/// <summary>Ação apresentada no Resolver; as chaves L10n são resolvidas na UI.</summary>
public sealed record ResolverActionPlan(
    ResolverAction Action,
    string TitleKey,
    string SummaryKey,
    bool TechnicianOnly = false,
    bool Reversible = true);

/// <summary>Problema que pode ser tratado por software, com as ações propostas.</summary>
public sealed record ResolverFinding(
    string Key,
    string TitleKey,
    string SummaryKey,
    IReadOnlyList<ResolverActionPlan> Actions)
{
    /// <summary>Nome da parte que falha, para os títulos que levam um nome.</summary>
    public string? Name { get; init; }

    public string Title => Name is null ? L10n.T(TitleKey) : L10n.F(TitleKey, Name);
}

/// <summary>Um ponto que o Reparar olhou. Status: "pass", "warn" ou "skipped" (não foi lido).</summary>
public sealed record ResolverCheck(string TitleKey, string Status);

/// <summary>Problema físico — não se resolve por software; entra no orçamento.</summary>
public sealed record ResolverHardwareFinding(string Key, string TitleKey, string SummaryKey);

/// <summary>Plano puro do separador Resolver, testável sem WPF.</summary>
public sealed record ResolutionPlan(
    IReadOnlyList<ResolverFinding> Software,
    IReadOnlyList<ResolverHardwareFinding> Hardware,
    bool HasTechnicianOnlySuggestion)
{
    public static readonly ResolutionPlan Empty = new([], [], false);

    /// <summary>O que foi verificado. Só vem preenchido quando há pouco ou nada a propor.</summary>
    public IReadOnlyList<ResolverCheck> Checks { get; init; } = [];

    /// <summary>Manutenção que se pode fazer mesmo sem problema. Nunca vem escolhida.</summary>
    public IReadOnlyList<ResolverActionPlan> Maintenance { get; init; } = [];

    public bool HasSteps => Software.Count > 0 || Hardware.Count > 0;
};

public sealed record ResolverActionGroup(ResolverActionPlan Action, IReadOnlyList<ResolverFinding> Findings);

/// <summary>
/// Decide o que o Resolver mostra a partir do relatório. Não inventa causa:
/// cada cartão nasce de checks medidos; sem evidência não há passo proposto.
/// </summary>
public static class ResolutionPlanner
{
    public static IReadOnlyList<ResolverActionGroup> ActionGroups(ResolutionPlan plan, bool technician) =>
        plan.Software.SelectMany(f => f.Actions.Select(a => (Finding: f, Action: a)))
            .Where(x => !x.Action.TechnicianOnly || technician)
            .GroupBy(x => x.Action.Action)
            .Select(g => new ResolverActionGroup(g.First().Action, g.Select(x => x.Finding).Distinct().ToList()))
            .ToList();

    private static readonly ResolverActionPlan Trim = new(
        ResolverAction.TrimCaches,
        "resolver.action.trim.title", "resolver.action.trim.summary", Reversible: false);
    private static readonly ResolverActionPlan CloseApps = new(
        ResolverAction.CloseBackgroundApps,
        "resolver.action.closeapps.title", "resolver.action.closeapps.summary", Reversible: false);
    private static readonly ResolverActionPlan Saver = new(
        ResolverAction.BatterySaver,
        "resolver.action.saver.title", "resolver.action.saver.summary");
    private static readonly ResolverActionPlan Animations = new(
        ResolverAction.DisableAnimations,
        "resolver.action.animations.title", "resolver.action.animations.summary");
    private static readonly ResolverActionPlan ClearCaches = new(
        ResolverAction.ClearSelectedCaches,
        "resolver.action.clearcache.title", "resolver.action.clearcache.summary",
        TechnicianOnly: true);

    private static readonly ResolverActionPlan DisableNfc = new(
        ResolverAction.DisableNfc,
        "resolver.action.nfc.title", "resolver.action.nfc.summary");

    /// <summary>
    /// Cópia do estado vazio do Resolver. «Sem scan» e «scan feito, nada a
    /// resolver» são situações diferentes — mostrar a mesma frase nas duas
    /// fazia um telemóvel são (100/100) dizer «execute um scan primeiro»
    /// logo a seguir ao scan (bug visto no Samsung A10).
    /// </summary>
    public static (string TitleKey, string DescKey) EmptyStateCopy(bool hasScan, bool hasProblems = false) =>
        hasScan && hasProblems
            ? ("resolver.empty.nosteps.title", "resolver.empty.nosteps.desc")
        : hasScan
            ? ("resolver.empty.clean.title", "resolver.empty.clean.desc")
            : ("resolver.empty.title", "resolver.empty.desc");

    public static ResolutionPlan Build(DeviceReport? report)
    {
        if (report is null) return ResolutionPlan.Empty;
        string? Status(string key) => report.Results.TryGetValue(key, out var check) ? check.Status : null;
        bool Bad(params string[] keys) => keys.Any(k => Status(k) is "warn" or "fail");

        var software = new List<ResolverFinding>();
        // As ações de software correm a receita ADB de manutenção (Android-only):
        // num iPhone não faz sentido propor passos que o Resolver nunca pode aplicar.
        var supportsSoftwareMaintenance = !report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase);
        if (supportsSoftwareMaintenance)
        {
            if (Bad("perf.thermal", "power.thermal", "logs.thermal", "logs.panics", "perf.throttle", "thermal.status"))
            {
                software.Add(new ResolverFinding(
                    "thermal",
                    "resolver.thermal.title",
                    "resolver.thermal.summary",
                    [CloseApps, Saver]));
            }
            if (Bad("storage", "storage.wear") || PercentLow(report))
            {
                software.Add(new ResolverFinding(
                    "storage",
                    "resolver.storage.title",
                    "resolver.storage.summary",
                    [Trim, CloseApps]));
            }
            if (Bad("perf.battery", "power.resistance"))
            {
                software.Add(new ResolverFinding(
                    "battery-drain",
                    "resolver.battery.title",
                    "resolver.battery.summary",
                    [CloseApps, Saver]));
            }
            if (software.Count > 0)
            {
                ResolverActionPlan[] caches = CanClearSelectedCaches(report) ? [ClearCaches] : [];
                ResolverActionPlan[] extra = software[0].Key == "storage" ? [Animations, ..caches] : caches;
                software[0] = software[0] with
                {
                    Actions = [..software[0].Actions, ..extra],
                };
            }
        }

        var hardware = new List<ResolverHardwareFinding>();
        if (Bad("test.touch", "test.screen", "test.edges", "checklist.screen_visual"))
            hardware.Add(new ResolverHardwareFinding("screen",
                "resolver.hardware.screen.title", "resolver.evidence.screen"));
        if (Bad("power.charge", "usb.stability", "perf.usb", "checklist.charge_port"))
            hardware.Add(new ResolverHardwareFinding("port",
                "resolver.hardware.port.title", "resolver.evidence.port"));
        if (Bad("battery.capacity", "battery.health"))
            hardware.Add(new ResolverHardwareFinding("battery",
                "resolver.hardware.battery.title", "resolver.evidence.battery"));

        var technicianOnly = software.Count > 0 && CanClearSelectedCaches(report);
        var quiet = software.Count == 0 && hardware.Count == 0;
        // A parte do sistema que falha sem parar. Só o NFC tem um passo seguro aqui.
        if (supportsSoftwareMaintenance && CrashSource.Of(report) is { } source)
        {
            var nfc = source.Id == "nfc";
            software.Add(new ResolverFinding("crash-" + source.Id, "area.headline.crashsource",
                source.Off ? "resolver.nfc.off" : nfc ? "resolver.nfc.summary" : "area.explain.crashsource",
                nfc && !source.Off ? [DisableNfc] : [])
            {
                Name = source.Name,
            });
        }

        return new ResolutionPlan(software, hardware, technicianOnly)
        {
            Checks = quiet ? Checked(report) : [],
            Maintenance = quiet && supportsSoftwareMaintenance ? [Trim, CloseApps] : [],
        };
    }

    /// <summary>O que não se conseguiu ler sai como não testado, nunca como bom.</summary>
    private static IReadOnlyList<ResolverCheck> Checked(DeviceReport report)
    {
        ResolverCheck Check(string name, params string[] keys)
        {
            var read = keys.Select(k => report.Results.GetValueOrDefault(k))
                .Where(c => c?.Status is "pass" or "info" or "warn" or "fail"
                    && !string.IsNullOrWhiteSpace(c.Value) && c.Value.Trim() != "—")
                .ToList();
            return new ResolverCheck("resolver.check." + name,
                read.Count == 0 ? "skipped" : read.Any(c => c!.Status is "warn" or "fail") ? "warn" : "pass");
        }
        return
        [
            Check("thermal", "battery.temperature", "perf.thermal", "power.thermal", "logs.thermal", "perf.throttle", "thermal.status"),
            Check("storage", "storage"),
            Check("drain", "perf.battery", "power.resistance"),
            Check("crashes", "logs.crashes", "logs.bugreport", "logs.panics"),
            Check("screen", "test.touch", "test.screen", "checklist.screen_visual"),
            Check("port", "power.charge", "usb.stability", "perf.usb", "checklist.charge_port"),
            Check("battery", "battery.capacity", "battery.health", "battery.cycles"),
        ];
    }

    /// <summary>Chave manual preservada no relatório para um item físico proposto ao orçamento.</summary>
    public static string QuoteKey(string hardwareKey) => $"service.quote.{hardwareKey}";

    /// <summary>Entradas da receita de manutenção correspondentes às ações escolhidas.</summary>
    public static IReadOnlyDictionary<string, object?> RecipeInputs(IEnumerable<ResolverAction> actions)
    {
        var set = actions.ToHashSet();
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["trim"] = set.Contains(ResolverAction.TrimCaches),
            ["clearcache"] = set.Contains(ResolverAction.ClearSelectedCaches),
            ["forcestop"] = false,
            ["killall"] = set.Contains(ResolverAction.CloseBackgroundApps),
            ["animoff"] = set.Contains(ResolverAction.DisableAnimations),
            ["animrestore"] = false,
            ["batteryopt"] = false,
            ["saver"] = set.Contains(ResolverAction.BatterySaver) ? "on" : "keep",
            ["nfcoff"] = set.Contains(ResolverAction.DisableNfc),
        };
    }

    // Antes do Android 13 não há forma de limpar só a cache de uma app por USB.
    private static bool CanClearSelectedCaches(DeviceReport report) =>
        int.TryParse(report.Device.OsVersion?.Split('.')[0], out var major) && major >= 13;

    private static bool PercentLow(DeviceReport report)
    {
        if (!report.Results.TryGetValue("storage", out var check) || check.Value is null) return false;
        var text = check.Value;
        // Aceita «97% usado» e variantes localizadas/sem rótulo, mas não
        // confunde percentagem de espaço livre («90% livre/free») com usado.
        if (text.Contains("livre", StringComparison.OrdinalIgnoreCase)
            || text.Contains("free", StringComparison.OrdinalIgnoreCase)
            || text.Contains("libre", StringComparison.OrdinalIgnoreCase))
            return false;
        var pct = text.IndexOf('%');
        if (pct <= 0) return false;
        var start = pct - 1;
        while (start >= 0 && (char.IsDigit(text[start]) || text[start] is ',' or '.')) start--;
        return double.TryParse(text[(start + 1)..pct].Replace(',', '.'),
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var used) && used >= 85;
    }
}
