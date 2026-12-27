using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

public enum AssistantTopic { Slow, Hot, BatteryDrain, Charging, Screen, Network, Selling }
public enum AssistantAction { OpenResolver, RunTests, InspectExterior, AddScreenToQuote, AddPortToQuote, AddBatteryToQuote, SaveReport }
public sealed record AssistantEvidence(string Text, DeviceArea Area);
public sealed record AssistantProposal(AssistantAction Action, string Title, string Explanation, string ButtonText);
public sealed record AssistantAnswer(string Text, IReadOnlyList<AssistantEvidence> Evidence, AssistantProposal? Proposal);

/// <summary>
/// Responde a queixas com regras locais sobre as medições do relatório.
/// Sem medição que sustente a resposta, diz-se que a causa não aparece.
/// </summary>
public static class AssistantGuide
{
    /// <summary>No máximo três temas, os mais prováveis para este relatório.</summary>
    public static IReadOnlyList<AssistantTopic> SuggestedTopics(DeviceReport report)
    {
        var ranked = Enum.GetValues<AssistantTopic>()
            .Where(t => t != AssistantTopic.Selling)
            .Select(t => (Topic: t, Score: Evidence(t, report).Sum(e => e.Weight)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Topic)
            .Select(x => x.Topic)
            .Take(2)
            .ToList();
        ranked.Add(AssistantTopic.Selling);
        foreach (var topic in new[] { AssistantTopic.BatteryDrain, AssistantTopic.Slow })
            if (ranked.Count < 3 && !ranked.Contains(topic))
                ranked.Add(topic);
        return ranked;
    }

    public static string TopicText(AssistantTopic topic, bool personal) =>
        L10n.T($"assistant.topic.{Slug(topic)}.{(personal ? "personal" : "shop")}");

    // Expressões nas quatro línguas, já sem acentos nem maiúsculas.
    private static readonly (AssistantTopic Topic, Regex Pattern)[] Patterns =
    [
        (AssistantTopic.Slow, Rx(@"\b(lento|lenta|lentos|devagar|slow|slowly|sluggish|lag|lags|laggy|lagging|freezes|freezing|encrava\w*|trava|travando|engasga\w*|rame|ramer|rament|lent)\b|\b(est|tres|trop|si) lente\b")),
        (AssistantTopic.Hot, Rx(@"\b(aquec\w*|sobreaquec\w*|quente|calor|calienta\w*|caliente|hot|heats?|heating|overheat\w*|chauff\w*|surchauff\w*|chaud)\b")),
        (AssistantTopic.BatteryDrain, Rx(@"\bsem bateria\b|\bsin bateria\b|\bplus de batterie\b|\bbateria (\w+ ){0,2}?(acaba\w*|dura|descarrega\w*|gasta\w*|agota\w*|descarga|aguenta|vai abaixo)\b|\b(gasta|consome|come|gasto de|consume|gastando)( \w+){0,3}? (a )?bateria\b|\b(se )?descarrega\b|\bse descarga\b|\bbattery (\w+ ){0,2}?(drain\w*|dies|dying|runs|running|life|lasts?)\b|\bdrain\w*\b|\bbatterie (\w+ ){0,2}?(vide|vider|decharge|tient|dure)\b|\bse (vide|decharge)\b|\bautonom\w+")),
        (AssistantTopic.Charging, Rx(@"\b(nao|no|ne|not|wont|cant|doesnt|isnt) (\w+ ){0,2}?(carrega|carregar|carga|cargar|charge|charging|recharge)\b|\b(carrega|carregar|carga|charges?) ((muito|bastante|tao|mais|muy|tres|very) )?(devagar|mal|lento|lentamente|slowly)\b|\b(carregamento|carregador|cargador|charger|charging|chargeur|recharge|porta de carga|puerto de carga|charging port|port de charge)\b(( (e|es|esta|is|est|muito|muy|tres|very|too|trop)){0,2} (lent\w*|devagar|despacio|slow\w*)\b)?|\bslow charg\w*|\b(carrega|carregar|cargar)\b")),
        (AssistantTopic.Screen, Rx(@"\b(ecra|pantalla|screen|display|ecran|toque|touch|touchscreen|tactil|tactile|vidro partido)\b")),
        (AssistantTopic.Network, Rx(@"\b(wi ?fi|bluetooth|sem rede|a rede|de rede|sinal|signal|senal|reseau|cobertura|coverage|network|internet|cartao sim|sim card|tarjeta sim|carte sim|no sim)\b|\b(sin|la|de) red\b")),
        (AssistantTopic.Selling, Rx(@"\b(vender|vendo|venda|venta|revender|revenda|retoma|sell|selling|resale|trade ?in|vendre|revendre|vente|reprise)\b")),
    ];

    private static readonly Regex BareBattery = Rx(@"\b(bateria|battery|batterie)\b");

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.Compiled);

    /// <summary>Reconhece a queixa escrita nas quatro línguas. null quando não reconhece.</summary>
    public static AssistantTopic? Match(string text) =>
        MatchAll(text) is [var first, ..] ? first : null;

    /// <summary>Todas as queixas da frase, pela ordem em que foram escritas.</summary>
    public static IReadOnlyList<AssistantTopic> MatchAll(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var normal = Normalize(text);
        var hits = new List<(AssistantTopic Topic, int End)>();
        foreach (var (topic, hit) in Patterns
            .SelectMany(p => p.Pattern.Matches(normal).Select(m => (p.Topic, Hit: m)))
            .OrderBy(x => x.Hit.Index)
            .ThenByDescending(x => x.Hit.Length))
            // «carrega devagar» é uma queixa só, não também «lento».
            if (hits.TrueForAll(h => h.Topic != topic && hit.Index >= h.End)) hits.Add((topic, hit.Index + hit.Length));
        // «bateria» sozinha só conta quando nada mais específico apareceu.
        if (hits.Count == 0) return BareBattery.IsMatch(normal) ? [AssistantTopic.BatteryDrain] : [];
        return [.. hits.Select(h => h.Topic)];
    }

    private static string Normalize(string text)
    {
        var result = new StringBuilder();
        var joined = Regex.Replace(text.ToLowerInvariant(), "n['’]t\\b", "nt");
        foreach (var c in joined.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            // «won't» fica «wont»; em «l'écran» o apóstrofo separa palavras.
            result.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return Regex.Replace(result.ToString(), @"\s+", " ").Trim();
    }

    /// <summary>A queixa que corresponde ao problema da área. null quando nenhuma serve.</summary>
    public static AssistantTopic? TopicFor(DeviceAreaView area) => area.Area switch
    {
        DeviceArea.Battery => area.Readings
            .Where(r => r.Status is "warn" or "fail")
            .OrderByDescending(r => DeviceAreasPresenter.Rank(r.Status))
            .Select(r => r.Key).FirstOrDefault() is { } worst && ChargingKeys.Contains(worst)
                ? AssistantTopic.Charging : AssistantTopic.BatteryDrain,
        DeviceArea.Thermal => AssistantTopic.Hot,
        DeviceArea.Storage or DeviceArea.Performance => AssistantTopic.Slow,
        DeviceArea.Screen => AssistantTopic.Screen,
        DeviceArea.Network => AssistantTopic.Network,
        DeviceArea.Security => AssistantTopic.Selling,
        _ => null,
    };

    private static readonly string[] ChargingKeys =
        ["power.charge", "usb.stability", "perf.usb", "checklist.charge_port"];

    /// <summary>
    /// canApply: aparelho ligado e Android. Sem ele nunca propõe OpenResolver.
    /// canTest: o aparelho do relatório está ligado. Sem ele pede para o ligar.
    /// </summary>
    public static AssistantAnswer Answer(AssistantTopic topic, DeviceReport report, bool canApply, bool canTest = true)
    {
        var found = Evidence(topic, report)
            .OrderByDescending(e => e.Weight)
            .Select(e => new AssistantEvidence(e.Text, e.Area))
            .ToList();
        var text = found.Count > 0
            ? L10n.T($"assistant.answer.{Slug(topic)}")
            : L10n.T(topic == AssistantTopic.Selling ? "assistant.answer.selling.ready" : "assistant.answer.unknown");
        return new AssistantAnswer(text, found, Propose(topic, report, canApply, canTest, found.Count > 0));
    }

    private static AssistantProposal? Propose(AssistantTopic topic, DeviceReport report, bool canApply, bool canTest, bool hasEvidence)
    {
        var plan = ResolutionPlanner.Build(report);
        bool Software(params string[] findings) =>
            canApply && report.Platform.Equals("android", StringComparison.OrdinalIgnoreCase)
            && plan.Software.Any(f => findings.Contains(f.Key) && f.Actions.Count > 0);
        bool Hardware(string key) => plan.Hardware.Any(f => f.Key == key);
        var screenUntested = ScreenUntested(report);
        var exteriorUntested = ExteriorUntested(report);

        AssistantAction? action = topic switch
        {
            AssistantTopic.Slow when Software("storage", "thermal", "crash-nfc") => AssistantAction.OpenResolver,
            AssistantTopic.Hot when Software("thermal") => AssistantAction.OpenResolver,
            AssistantTopic.BatteryDrain when Hardware("battery") => AssistantAction.AddBatteryToQuote,
            AssistantTopic.BatteryDrain when Software("battery-drain") => AssistantAction.OpenResolver,
            AssistantTopic.Charging when Hardware("port") => AssistantAction.AddPortToQuote,
            AssistantTopic.Screen when Hardware("screen") => AssistantAction.AddScreenToQuote,
            AssistantTopic.Screen when screenUntested => AssistantAction.RunTests,
            AssistantTopic.Screen when !report.Results.ContainsKey("checklist.screen_visual") => AssistantAction.InspectExterior,
            AssistantTopic.Network when !report.Results.ContainsKey("checklist.sim_tray") => AssistantAction.InspectExterior,
            AssistantTopic.Selling when screenUntested => AssistantAction.RunTests,
            AssistantTopic.Selling when exteriorUntested => AssistantAction.InspectExterior,
            AssistantTopic.Selling => AssistantAction.SaveReport,
            _ when hasEvidence => AssistantAction.SaveReport,
            AssistantTopic.Network => null,
            _ => AssistantAction.RunTests,
        };
        if (action is not { } chosen) return null;
        var slug = chosen.ToString().ToLowerInvariant();
        if (chosen == AssistantAction.RunTests && !canTest)
            return new AssistantProposal(chosen, L10n.T("assistant.action.savereport.connect.title"),
                L10n.T("assistant.action.runtests.connect.explain"), "");
        // Há passos que ajudam, mas só com o aparelho ligado: diz-se isso em vez
        // de apresentar o relatório como se resolvesse a queixa.
        var needsPhone = chosen == AssistantAction.SaveReport && !canApply
            && report.Platform.Equals("android", StringComparison.OrdinalIgnoreCase)
            && topic is AssistantTopic.Slow or AssistantTopic.Hot or AssistantTopic.BatteryDrain
            && plan.Software.Any(f => f.Actions.Count > 0
                && f.Key is ("storage" or "thermal" or "battery-drain" or "crash-nfc"));
        if (needsPhone) slug += ".connect";
        else if (chosen == AssistantAction.SaveReport && topic == AssistantTopic.Slow && CrashSource.Of(report) is { } source)
            slug += source.Off ? ".nfcoff" : ".crashes";
        return new AssistantProposal(chosen,
            L10n.T($"assistant.action.{slug}.title"),
            L10n.T($"assistant.action.{slug}.explain"),
            L10n.T($"assistant.action.{slug}.button"));
    }

    private static bool ScreenUntested(DeviceReport report) =>
        !new[] { "test.touch", "test.screen" }.Any(k =>
            report.Results.TryGetValue(k, out var c) && c.Status is not ("skipped" or "unavailable"));

    private static bool ExteriorUntested(DeviceReport report) =>
        !report.Results.Any(kv => DeviceAreasPresenter.AreaOf(kv.Key) == DeviceArea.Exterior
            && kv.Value.Status != "skipped");

    private static List<(string Text, DeviceArea Area, int Weight)> Evidence(AssistantTopic topic, DeviceReport report)
    {
        var secrets = DeviceAreasPresenter.Secrets(report);
        var list = new List<(string, DeviceArea, int)>();
        void Cite(string key)
        {
            if (!report.Results.TryGetValue(key, out var check) || check.Status == "unavailable") return;
            var value = DeviceAreasPresenter.Value(report, key, check, secrets);
            var text = key == "memory" ? L10n.F("assistant.evidence.memory", value)
                : (key == "logs.crashes" ? CrashSource.Summary(check) : null)
                    ?? L10n.F("assistant.evidence", DeviceAreasPresenter.Label(key), value);
            list.Add((DeviceAreasPresenter.Clean(text, secrets), DeviceAreasPresenter.AreaOf(key)!.Value,
                Math.Max(1, DeviceAreasPresenter.Rank(check.Status))));
        }
        void Bad(params string[] keys)
        {
            foreach (var key in keys)
                if (report.Results.TryGetValue(key, out var c) && c.Status is "warn" or "fail")
                    Cite(key);
        }
        double? Number(string key) =>
            report.Results.TryGetValue(key, out var c) && c.Status is not ("unavailable" or "skipped")
                ? DeviceAreasPresenter.FirstNumber(c.Value) : null;
        void Battery()
        {
            if (report.Results.TryGetValue("battery.capacity", out var c)
                && c.Status is not ("unavailable" or "skipped")
                && DeviceAreasPresenter.Percent(c.Value) < 80)
                Cite("battery.capacity");
            else Bad("battery.capacity");
            Bad("battery.health", "battery.cycles", "power.resistance", "perf.battery");
        }
        void Temperatures()
        {
            foreach (var key in new[] { "battery.temperature", "battery.temp" })
                if (Number(key) > 40) Cite(key);
            Bad("power.temp", "power.thermal", "perf.thermal", "perf.throttle", "logs.thermal", "thermal.status");
        }

        switch (topic)
        {
            case AssistantTopic.Slow:
                if (DeviceAreasPresenter.UsedShare(report) >= 0.85) Cite("storage");
                if (Number("memory") < 3.5) Cite("memory");
                Temperatures();
                Bad("storage.wear", "logs.crashes");
                break;
            case AssistantTopic.Hot:
                Temperatures();
                Bad("logs.panics");
                break;
            case AssistantTopic.BatteryDrain:
                Battery();
                break;
            case AssistantTopic.Charging:
                Bad(ChargingKeys);
                break;
            case AssistantTopic.Screen:
                Bad("test.screen", "test.touch", "test.edges", "test.touchrate", "sensor.multitouch",
                    "checklist.screen_visual");
                break;
            case AssistantTopic.Network:
                Bad("device.sim", "device.wifi", "device.bluetooth", "checklist.sim_tray");
                break;
            case AssistantTopic.Selling:
                Bad("security.accounts", "security.mdm", "device.activation", "security.warranty",
                    "security.root", "security.bootloader", "security.oemunlock", "logs.panics");
                // No Android, warn é o PIN do cartão do cliente. O iPhone não distingue
                // o PIN do bloqueio de operadora: falta confirmar.
                if (report.Results.TryGetValue("device.sim", out var sim)
                    && (sim.Status == "fail" || sim.Status == "warn"
                        && report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase)))
                    Cite("device.sim");
                // O que não se conseguiu ler fica por confirmar, nunca como bom.
                foreach (var key in new[] { "security.accounts", "security.findmy", "security.mdm", "security.bootloader" })
                    if (report.Results.TryGetValue(key, out var c) && c.Status == "skipped")
                        Cite(key);
                Battery();
                Bad("power.charge", "usb.stability");
                foreach (var key in report.Results.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    if (key.StartsWith("test.", StringComparison.Ordinal)
                        || key.StartsWith("sensor.", StringComparison.Ordinal)
                        || key.StartsWith("checklist.", StringComparison.Ordinal))
                        Bad(key);
                if (ScreenUntested(report))
                    list.Add((L10n.T("assistant.missing.screen"), DeviceArea.Screen, 2));
                if (ExteriorUntested(report))
                    list.Add((L10n.T("assistant.missing.exterior"), DeviceArea.Exterior, 2));
                break;
        }
        return list;
    }

    private static string Slug(AssistantTopic topic) => topic.ToString().ToLowerInvariant();
}
