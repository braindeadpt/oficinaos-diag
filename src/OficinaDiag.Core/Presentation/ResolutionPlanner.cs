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
}

/// <summary>Ação apresentada no Resolver; as chaves L10n são resolvidas na UI.</summary>
public sealed record ResolverActionPlan(
    ResolverAction Action,
    string TitleKey,
    string SummaryKey,
    bool TechnicianOnly = false);

/// <summary>Problema que pode ser tratado por software, com as ações propostas.</summary>
public sealed record ResolverFinding(
    string Key,
    string TitleKey,
    string SummaryKey,
    IReadOnlyList<ResolverActionPlan> Actions);

/// <summary>Problema físico — não se resolve por software; entra no orçamento.</summary>
public sealed record ResolverHardwareFinding(string Key, string TitleKey, string SummaryKey);

/// <summary>Plano puro do separador Resolver, testável sem WPF.</summary>
public sealed record ResolutionPlan(
    IReadOnlyList<ResolverFinding> Software,
    IReadOnlyList<ResolverHardwareFinding> Hardware,
    bool HasTechnicianOnlySuggestion)
{
    public static readonly ResolutionPlan Empty = new([], [], false);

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
        "resolver.action.trim.title", "resolver.action.trim.summary");
    private static readonly ResolverActionPlan CloseApps = new(
        ResolverAction.CloseBackgroundApps,
        "resolver.action.closeapps.title", "resolver.action.closeapps.summary");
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
            if (Bad("perf.thermal", "power.thermal", "logs.thermal", "logs.panics", "perf.throttle"))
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

        return new ResolutionPlan(software, hardware, software.Count > 0 && CanClearSelectedCaches(report));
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
