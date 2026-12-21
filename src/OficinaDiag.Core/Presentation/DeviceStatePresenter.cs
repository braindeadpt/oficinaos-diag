using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OficinaDiag.Devices;
using OficinaDiag.Grading;
using OficinaDiag.Zones;

namespace OficinaDiag.Presentation;

/// <summary>Linha simples de estado, já sem nomes técnicos.</summary>
public sealed record DeviceStateItem(
    string Key,
    string Status,
    string Title,
    string Summary,
    string CustomerTitle,
    string CustomerSummary,
    string Detail,
    DeviceZone? Zone,
    bool CanTest,
    bool Critical);

/// <summary>Marcador do mapa, independente da UI WPF.</summary>
public sealed record PhoneMarkerModel(DeviceZone Zone, int Number, string Label, double? X = null, double? Y = null);

/// <summary>Facto curto do aparelho/diagnóstico na coluna do mapa.</summary>
public sealed record DeviceFact(string Label, string Value);

/// <summary>Apresentação completa do ecrã Estado — só linguagem de loja/cliente.</summary>
public sealed record DeviceStatePresentation(
    string DeviceName,
    string Headline,
    string Subtitle,
    SimpleGrade FunctionalGrade,
    SimpleGrade AspectGrade,
    IReadOnlyList<DeviceStateItem> Items,
    IReadOnlyList<PhoneMarkerModel> Markers,
    IReadOnlyList<DeviceFact> Facts,
    IReadOnlyList<string> TechnicalLines,
    string? AiOfferTitle,
    string? AiOfferDescription,
    string ReportId,
    DateTimeOffset CollectedAt,
    IReadOnlyList<string> RestrictedTokens)
{
    public int Tested { get; init; }
    public int Total { get; init; }
    public int Approved { get; init; }
}

/// <summary>Problema que pode ser mostrado ao cliente — sem identificadores nem detalhes internos.</summary>
public sealed record CustomerIssue(int Number, string Title, string Summary);

/// <summary>
/// Lista branca do modo cliente. Os únicos campos são os permitidos pelo
/// redesenho: modelo, veredicto, problemas simples, bateria, QR (quando existir)
/// e nome da loja. Não há IMEI, série, notas, preços, códigos nem URLs.
/// </summary>
public sealed record CustomerPresentation(
    string ShopName,
    string DeviceName,
    string Headline,
    string Subtitle,
    IReadOnlyList<CustomerIssue> Issues,
    int? BatteryPercent,
    string? BatterySummary,
    IReadOnlyList<PhoneMarkerModel> Markers,
    string? ReportQrPayload);

/// <summary>
/// Converte o relatório técnico nas três camadas do redesenho. É aqui — não
/// na UI — que se decidem agrupamentos, severidade, marcadores e a lista
/// branca do cliente, para as regras ficarem cobertas por testes.
/// </summary>
public static class DeviceStatePresenter
{
    private enum GroupId
    {
        Screen, Battery, Charging, Thermal, Connectivity, Sim, CameraAudio,
        Sensors, Storage, Exterior, Security,
    }

    private sealed record Entry(string Key, string Status, string Text, DeviceZone? Zone);

    public static DeviceStatePresentation Build(DeviceReport report)
    {
        var grouped = new Dictionary<GroupId, List<Entry>>();
        foreach (var (key, check) in report.Results.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (IsMeta(key)) continue;
            if (!TryGroup(key, out var group)) continue;
            // «unavailable» é a medição que o aparelho não tem («não
            // disponível neste aparelho», «requer root», «sem bateria
            // exposta») — nunca vai poder ser testada nele. Tratá-la como
            // falta tornava a nota provisória para sempre e punha «Não
            // testado» em grupos medidos (bug visto no Samsung A10: bateria
            // testada marcada como não testada porque a contagem de ciclos
            // não existe no hardware). É transparente no veredicto e fica
            // nas linhas técnicas para o técnico. «skipped» é diferente:
            // a leitura existe mas falhou ou ficou por correr — conta para
            // a cobertura e segura a nota provisória com o motivo visível.
            if (check.Status == "unavailable") continue;
            if (IsTechnicalOnlyReading(key, check)) continue;
            var text = HumanText(key, check);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!grouped.TryGetValue(group, out var entries)) grouped[group] = entries = [];
            entries.Add(new Entry(key, check.Status, text, ZoneMap.ForTest(key)));
        }

        // O scan USB não corre os testes interativos no ecrã. A falta entra
        // no próprio grupo do ecrã — nunca como uma segunda linha com o mesmo
        // nome — para a cobertura e o botão «testar agora» contarem uma vez.
        if (!report.Results.ContainsKey("test.touch") && !report.Results.ContainsKey("test.screen"))
        {
            if (!grouped.TryGetValue(GroupId.Screen, out var screenEntries))
                grouped[GroupId.Screen] = screenEntries = [];
            screenEntries.Add(new Entry("test.screen", "skipped",
                L10n.T("state.item.screentest.summary"), DeviceZone.Screen));
        }

        var items = new List<DeviceStateItem>();
        foreach (var (group, entries) in grouped.OrderBy(kv => GroupOrder(kv.Key)))
        {
            var status = CombinedStatus(entries);
            // Segurança verde/info esconde-se do «Está bem» (não é conversa
            // de balcão), mas um «skipped» de segurança é uma incógnita com
            // risco real — um iPhone sai sempre com Find My por verificar —
            // e tem de ser visível como motivo da nota provisória.
            if (group == GroupId.Security && status is not ("warn" or "fail" or "skipped")) continue;
            if (!IncludeInState(group, status, entries)) continue;

            var culprit = entries
                .OrderByDescending(e => SeverityRank(e.Status))
                .ThenBy(e => e.Key, StringComparer.Ordinal)
                .First();
            var anomalies = entries.Where(e => e.Status is "warn" or "fail").ToList();
            var summary = SummaryFor(group, status, culprit, entries);
            var detail = anomalies.Count == 0 ? "" : string.Join(Environment.NewLine,
                anomalies.Select(e => e.Text).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct());
            // Um grupo com uma só anomalia repetiria no detalhe exatamente o
            // texto do resumo — expansão sem nada novo não merece existir.
            if (detail.Equals(summary, StringComparison.Ordinal)) detail = "";
            var canTest = entries.Any(e => e.Status == "skipped" && IsTestableKey(e.Key));
            items.Add(new DeviceStateItem(
                Key: entries[0].Key,
                Status: status,
                Title: GroupTitle(group),
                Summary: summary,
                CustomerTitle: CustomerIssueTitle(group),
                CustomerSummary: CustomerIssueSummary(group),
                Detail: detail,
                Zone: entries.Select(e => e.Zone).FirstOrDefault(z => z is not null),
                CanTest: canTest,
                Critical: entries.Any(e => IsCritical(e.Key, e.Status))));
        }

        items = items
            .OrderByDescending(i => SeverityRank(i.Status))
            .ThenBy(i => i.Status == "skipped" ? 1 : 0)
            .ThenBy(i => i.Title, StringComparer.CurrentCulture)
            .ToList();

        var attention = items.Where(i => i.Status is "warn" or "fail").ToList();
        var markers = new List<PhoneMarkerModel>();
        var number = 1;
        foreach (var item in attention)
        {
            if (item.Zone is not { } zone) continue;
            markers.Add(MarkerFor(zone, number++, item));
        }

        // O agrupamento é só visual. A regra Blancco conta os checks reais
        // com veredicto; se contássemos os grupos, oito leituras da bateria
        // viravam «um teste» e a cobertura deixava de significar alguma coisa.
        // «info» é medida/contexto sem veredicto — não entra no denominador.
        // Segurança conta para o grau como qualquer outro check real —
        // um aparelho com bloqueio de ativação ou MDM não pode sair A.
        // Esconder o verde de segurança é só uma regra de apresentação.
        var functionalEntries = grouped
            .SelectMany(kv => kv.Value)
            .Where(e => e.Status is "pass" or "warn" or "fail" or "skipped")
            .ToList();
        var tested = functionalEntries.Count(i => i.Status != "skipped");
        var total = functionalEntries.Count;
        var functional = GradeCalculator.Function(new FunctionGradeInput(
            total,
            tested,
            functionalEntries.Count(i => i.Status == "warn"),
            functionalEntries.Count(i => i.Status == "fail"),
            functionalEntries.Count(i => IsCritical(i.Key, i.Status))));
        var aspect = GradeCalculator.Aspect(AspectMarks(report));
        var headline = tested == 0 ? L10n.T("state.headline.empty") : Headline(attention, functional.Provisional);
        var subtitle = Subtitle(tested, total);
        var (aiTitle, aiDescription) = AiOffer(items);

        return new DeviceStatePresentation(
            DeviceName: DeviceName(report),
            Headline: headline,
            Subtitle: subtitle,
            FunctionalGrade: functional,
            AspectGrade: aspect,
            Items: items,
            Markers: markers,
            Facts: Facts(report),
            TechnicalLines: report.Results
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => TechnicalLine(kv.Key, kv.Value))
                .ToList(),
            AiOfferTitle: aiTitle,
            AiOfferDescription: aiDescription,
            ReportId: ReportId(report),
            CollectedAt: report.CollectedAt,
            RestrictedTokens: RestrictedTokens(report))
        {
            Tested = tested,
            Total = total,
            Approved = functionalEntries.Count(e => e.Status == "pass"),
        };
    }


    /// <summary>
    /// Marcador com posição quando o próprio resultado diz o sítio («canto
    /// inferior direito»); sem essa indicação o PhoneMap usa o centro da zona.
    /// </summary>
    private static PhoneMarkerModel MarkerFor(DeviceZone zone, int number, DeviceStateItem item)
    {
        var texto = string.Join(' ', item.Title, item.Summary, item.Detail);
        return ZoneLocationParser.TryParse(zone, texto, out var x, out var y)
            ? new PhoneMarkerModel(zone, number, item.Title, x, y)
            : new PhoneMarkerModel(zone, number, item.Title);
    }

    /// <summary>
    /// Vista do cliente por lista branca. Os problemas são os mesmos textos
    /// simples da camada 1, mas sem segurança/contas/bloqueios e sem o detalhe
    /// técnico da camada 2 — é deliberadamente menos do que a vista da loja.
    /// </summary>
    public static CustomerPresentation BuildCustomer(DeviceStatePresentation state, string shopName)
    {
        var physical = state.Items
            .Where(i => i.Status is "warn" or "fail")
            .Where(i => i.Zone is not null)
            .Where(i => !i.Key.StartsWith("security.", StringComparison.Ordinal)
                && i.Key != "device.activation")
            .Where(i => CustomerTextIsSafe(i.CustomerTitle, state) && CustomerTextIsSafe(i.CustomerSummary, state))
            .ToList();
        var issues = physical.Select((item, index) =>
            new CustomerIssue(index + 1, item.CustomerTitle, item.CustomerSummary)).ToList();
        var markers = new List<PhoneMarkerModel>();
        foreach (var (item, index) in physical.Select((item, index) => (item, index)))
        {
            if (item.Zone is { } zone)
                markers.Add(MarkerFor(zone, index + 1, item));
        }

        var batteryPercent = BatteryPercent(state);
        var batterySummary = batteryPercent is null ? null : BatteryCustomerSummary(batteryPercent.Value);
        var failCount = physical.Count(i => i.Status == "fail");
        var needsValidation = state.Items.Any(i =>
            (i.Status is "warn" or "fail" && !physical.Contains(i))
            || (i.Status == "skipped" && i.Key.StartsWith("security.", StringComparison.Ordinal)));
        var incomplete = state.FunctionalGrade.Provisional || state.Items.Any(i => i.Status == "skipped");
        var headline = needsValidation
            ? L10n.T("client.headline.validation")
            : failCount > 0
            ? L10n.T("client.headline.fail")
            : incomplete || issues.Count > 0 ? L10n.T("client.headline.completed") : L10n.T("client.headline.ok");
        var subtitle = needsValidation || incomplete
            ? ""
            : failCount > 0
            ? L10n.T("client.subtitle.fail")
            : issues.Count == 0
                ? L10n.T("client.subtitle.clean")
                : issues.Count == 1
                    ? L10n.T("client.subtitle.one")
                    : L10n.F("client.subtitle.many", issues.Count);

        return new CustomerPresentation(
            ShopName: CustomerTextIsSafe(shopName, state) ? shopName : "",
            DeviceName: CustomerTextIsSafe(state.DeviceName, state)
                ? state.DeviceName
                : L10n.T("state.device.unknown"),
            Headline: headline,
            Subtitle: subtitle,
            Issues: issues,
            BatteryPercent: batteryPercent,
            BatterySummary: batteryPercent is null || !CustomerTextIsSafe(batterySummary ?? "", state)
                ? null
                : batterySummary,
            Markers: markers,
            ReportQrPayload: null);
    }

    private static string CustomerIssueTitle(GroupId group) => L10n.T(group switch
    {
        GroupId.Screen => "client.issue.screen.title",
        GroupId.Battery => "client.issue.battery.title",
        GroupId.Charging => "client.issue.charging.title",
        GroupId.Thermal => "client.issue.thermal.title",
        GroupId.Connectivity => "client.issue.connectivity.title",
        GroupId.Sim => "client.issue.sim.title",
        GroupId.CameraAudio => "client.issue.cameraaudio.title",
        GroupId.Sensors => "client.issue.sensors.title",
        GroupId.Storage => "client.issue.storage.title",
        GroupId.Exterior => "client.issue.exterior.title",
        _ => "client.issue.generic.title",
    });

    private static string CustomerIssueSummary(GroupId group) => L10n.T(group switch
    {
        GroupId.Screen => "client.issue.screen.summary",
        GroupId.Battery => "client.issue.battery.summary",
        GroupId.Charging => "client.issue.charging.summary",
        GroupId.Thermal => "client.issue.thermal.summary",
        GroupId.Connectivity => "client.issue.connectivity.summary",
        GroupId.Sim => "client.issue.sim.summary",
        GroupId.CameraAudio => "client.issue.cameraaudio.summary",
        GroupId.Sensors => "client.issue.sensors.summary",
        GroupId.Storage => "client.issue.storage.summary",
        GroupId.Exterior => "client.issue.exterior.summary",
        _ => "client.issue.generic.summary",
    });

    private static string BatteryCustomerSummary(int percent) => L10n.T(
        percent >= 85 ? "client.battery.good"
        : percent >= 60 ? "client.battery.fair"
        : "client.battery.poor");

    /// <summary>
    /// Última linha de defesa da vista cliente: se um texto simples trouxer um
    /// identificador, URL, código ou preço — mesmo por um detalhe inesperado
    /// do coletor — esse item fica de fora em vez de ser mostrado ao cliente.
    /// </summary>
    private static bool CustomerTextIsSafe(string text, DeviceStatePresentation state)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var token in state.RestrictedTokens)
        {
            if (token.Length >= 4 && text.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\b\d{14,17}\b")) return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\b[A-Z0-9]{4}-[A-Z0-9]{4}\b")) return false;
        if (text.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
            || text.Contains("cloud.oficinaos", StringComparison.OrdinalIgnoreCase))
            return false;
        return !text.Contains('€')
            && !text.Contains("preço", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("price", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> RestrictedTokens(DeviceReport report)
    {
        var tokens = new List<string>();
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !tokens.Contains(value, StringComparer.OrdinalIgnoreCase))
                tokens.Add(value.Trim());
        }

        Add(report.Device.Serial);
        Add(report.Notes);
        foreach (var (key, check) in report.Results)
        {
            if (!key.StartsWith("identity.", StringComparison.Ordinal)
                && !key.Equals("battery.serial", StringComparison.Ordinal)
                && !key.EndsWith(".serial", StringComparison.Ordinal)
                && !key.EndsWith(".imei", StringComparison.Ordinal))
                continue;
            Add(check.Value);
            Add(check.Detail);
        }
        return tokens;
    }

    private static bool IsMeta(string key) =>
        key == "scan" || key == "os.version"
        || key.StartsWith("identity.", StringComparison.Ordinal)
        || key.StartsWith("grade.", StringComparison.Ordinal)
        || key.StartsWith("health.", StringComparison.Ordinal)
        || key.StartsWith("suggest.", StringComparison.Ordinal)
        || key.StartsWith("tpl.", StringComparison.Ordinal)
        || key.StartsWith("service.", StringComparison.Ordinal)
        || key is "power.session" or "perf.session" or "perf.workload" or "logs.bugreport";

    private static bool IsTechnicalOnlyReading(string key, CheckResult check) =>
        check.Status == "info" && key is "device.baseband" or "device.wifi" or "device.bluetooth";

    private static bool TryGroup(string key, out GroupId group)
    {
        group = key switch
        {
            "test.screen" or "test.touch" or "test.edges" or "test.touchrate"
                or "test.brightness" or "sensor.multitouch" or "checklist.screen_visual"
                or "display" or "screen.specs" => GroupId.Screen,
            "power.resistance" => GroupId.Battery,
            "power.charge" or "power.temp" or "power.thermal" or "usb.stability"
                or "perf.usb" or "checklist.charge_port" => GroupId.Charging,
            "perf.thermal" or "perf.throttle" or "perf.battery" or "perf.current"
                or "test.gpu" or "logs.panics" or "logs.thermal" or "logs.crashes" => GroupId.Thermal,
            "device.wifi" or "device.bluetooth" => GroupId.Connectivity,
            "device.sim" or "device.telephony" or "device.baseband" or "checklist.sim_tray" => GroupId.Sim,
            "test.camera_front" or "test.camera_back" or "sensor.speaker" or "sensor.earpiece"
                or "sensor.mic" or "checklist.cameras" or "checklist.speaker"
                or "checklist.earpiece" or "checklist.mic" or "checklist.biometrics" => GroupId.CameraAudio,
            "sensors" or "sensor.accel" or "sensor.gyro" or "sensor.orient" or "sensor.light"
                or "sensor.vibrate" or "test.gps" => GroupId.Sensors,
            "memory" or "storage" => GroupId.Storage,
            "checklist.frame" or "checklist.backglass" or "checklist.buttons" or "checklist.liquid" => GroupId.Exterior,
            "device.activation" => GroupId.Security,
            _ when key.StartsWith("battery.", StringComparison.Ordinal) => GroupId.Battery,
            _ when key.StartsWith("storage.", StringComparison.Ordinal) => GroupId.Storage,
            _ when key.StartsWith("security.", StringComparison.Ordinal) => GroupId.Security,
            _ => (GroupId)(-1),
        };
        if ((int)group >= 0) return true;

        // Regra de segurança para chaves novas: se o ZoneMap já lhes atribui um
        // sítio físico, entram no grupo desse sítio em vez de desaparecerem.
        group = ZoneMap.ForTest(key) switch
        {
            DeviceZone.Screen => GroupId.Screen,
            DeviceZone.Port => GroupId.Charging,
            DeviceZone.Sim => GroupId.Sim,
            DeviceZone.Cameras => GroupId.CameraAudio,
            DeviceZone.Back or DeviceZone.Frame or DeviceZone.Buttons => GroupId.Exterior,
            DeviceZone.Interior => GroupId.Sensors,
            _ => (GroupId)(-1),
        };
        return (int)group >= 0;
    }

    private static bool IncludeInState(GroupId group, string status, List<Entry> entries)
    {
        if (status is "warn" or "fail" or "skipped" or "pass") return true;
        // «info» não é um veredicto. Só entra quando é uma medida útil para a
        // conversa de balcão; métricas de contexto e segurança ficam nos
        // detalhes técnicos, não no «Está bem».
        return group is GroupId.Battery or GroupId.Storage or GroupId.Connectivity
            or GroupId.Sim or GroupId.Sensors or GroupId.CameraAudio
            && entries.Any(e => e.Status == "info");
    }

    private static string CombinedStatus(IEnumerable<Entry> entries)
    {
        var list = entries.ToList();
        if (list.Any(e => e.Status == "fail")) return "fail";
        if (list.Any(e => e.Status == "warn")) return "warn";
        if (list.Any(e => e.Status == "skipped")) return "skipped";
        if (list.Any(e => e.Status == "pass")) return "pass";
        return "info";
    }

    private static int SeverityRank(string status) => status switch
    {
        "fail" => 4,
        "warn" => 3,
        "skipped" => 2,
        "pass" => 1,
        _ => 0,
    };

    private static bool IsCritical(string key, string status) =>
        status == "fail" && key is "device.activation" or "security.mdm" or "test.touch";

    private static bool IsTestableKey(string key) =>
        key.StartsWith("test.", StringComparison.Ordinal)
        || key.StartsWith("sensor.", StringComparison.Ordinal)
        || key.StartsWith("checklist.", StringComparison.Ordinal);

    private static string HumanText(string key, CheckResult check)
    {
        var value = DeviceValueText.Simple(key, check.Value)?.Trim() ?? "";
        var detail = DeviceValueText.Detail(key, check.Detail)?.Trim() ?? "";
        if (value.Length == 0) return detail;
        // «sim»/«não»/«não testado» soltos não dizem nada a quem lê — o
        // detalhe é que carrega a frase («porta e cabo a carregar», não
        // «sim, porta e cabo…»; «Ainda não foi…», não «Não testado, Ainda…»).
        if (detail.Length > 0 && IsTrivialValue(value)) return detail;
        if (detail.Length == 0 || detail.Contains(value, StringComparison.OrdinalIgnoreCase)) return value;
        return value + ", " + LowerInitialWhenSentenceStart(detail);
    }

    private static string LowerInitialWhenSentenceStart(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && char.IsLower(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;

    private static bool IsTrivialValue(string value) =>
        value.Equals("não testado", StringComparison.OrdinalIgnoreCase)
        || value.Equals("não visto", StringComparison.OrdinalIgnoreCase)
        || value.Length <= 4 && value.ToLowerInvariant() is "sim" or "não" or "nao" or "yes" or "no" or "ok" or "sí" or "si" or "oui" or "non";

    private static string SummaryFor(GroupId group, string status, Entry culprit, List<Entry> entries)
    {
        if (status is "warn" or "fail" or "skipped") return culprit.Text;
        var preferred = group switch
        {
            GroupId.Battery => entries.FirstOrDefault(e => e.Key is "battery.capacity" or "battery.health")
                ?? entries.FirstOrDefault(e => e.Key == "battery.level") ?? culprit,
            GroupId.Storage => entries.FirstOrDefault(e => e.Key == "storage") ?? culprit,
            GroupId.Charging => entries.FirstOrDefault(e => e.Key == "power.charge") ?? culprit,
            GroupId.Thermal => entries.FirstOrDefault(e => e.Key == "perf.thermal") ?? culprit,
            _ => entries.FirstOrDefault(e => e.Status == "pass") ?? culprit,
        };
        return preferred.Text;
    }

    private static string GroupTitle(GroupId group) => L10n.T(group switch
    {
        GroupId.Screen => "state.item.screen",
        GroupId.Battery => "state.item.battery",
        GroupId.Charging => "state.item.charging",
        GroupId.Thermal => "state.item.thermal",
        GroupId.Connectivity => "state.item.connectivity",
        GroupId.Sim => "state.item.sim",
        GroupId.CameraAudio => "state.item.cameraaudio",
        GroupId.Sensors => "state.item.sensors",
        GroupId.Storage => "state.item.storage",
        GroupId.Exterior => "state.item.exterior",
        _ => "state.item.security",
    });

    private static int GroupOrder(GroupId group) => group switch
    {
        GroupId.Screen => 0,
        GroupId.Battery => 1,
        GroupId.Charging => 2,
        GroupId.Thermal => 3,
        GroupId.CameraAudio => 4,
        GroupId.Connectivity => 5,
        GroupId.Sim => 6,
        GroupId.Sensors => 7,
        GroupId.Storage => 8,
        GroupId.Exterior => 9,
        _ => 10,
    };

    private static IEnumerable<AspectMark> AspectMarks(DeviceReport report)
    {
        foreach (var item in ZoneChecklist.Items)
        {
            if (!report.Results.TryGetValue(item.Key, out var check) || check.Status == "skipped") continue;
            var zone = ZoneMap.ForTest(item.Key);
            if (zone is null) continue;
            var state = check.Status is "warn" or "fail"
                ? AspectInspectionState.Defect
                : check.Status == "info"
                    ? AspectInspectionState.NotApplicable
                    : AspectInspectionState.Good;
            yield return new AspectMark(zone.Value, state,
                (AspectDefectSeverity)item.Weight);
        }
    }

    private static string Headline(List<DeviceStateItem> attention, bool provisional)
    {
        var failures = attention.Where(i => i.Status == "fail").ToList();
        if (failures.Count > 1) return L10n.F("state.summary.failMany", failures.Count);
        if (failures.Count == 1)
        {
            var key = failures[0].Key;
            TryGroup(key, out var group);
            var area = L10n.T(group switch
            {
                GroupId.Screen => "state.summary.area.screen",
                GroupId.Battery => "state.summary.area.battery",
                GroupId.Charging => "state.summary.area.charging",
                GroupId.Thermal => "state.summary.area.thermal",
                GroupId.Connectivity => "state.summary.area.connectivity",
                GroupId.Sim => "state.summary.area.sim",
                GroupId.CameraAudio => "state.summary.area.cameraaudio",
                GroupId.Sensors => "state.summary.area.sensors",
                GroupId.Storage => "state.summary.area.storage",
                GroupId.Exterior => "state.summary.area.exterior",
                _ => "state.summary.area.security",
            });
            return L10n.F("state.summary.failOne", area);
        }
        if (attention.Count == 1) return L10n.T("state.summary.warnOne");
        if (attention.Count > 1) return L10n.F("state.summary.warnMany", attention.Count);
        return L10n.T(provisional ? "state.headline.provisional" : "state.headline.ok");
    }

    private static string Subtitle(int tested, int total)
    {
        if (total == 0) return "";
        if (total == 1) return L10n.T(tested == 0 ? "state.summary.remainingOne" : "state.subtitle.one");
        var text = L10n.F("state.subtitle.tests", tested, total);
        var remaining = total - tested;
        if (remaining > 0)
            text += " " + (remaining == 1
                ? L10n.T("state.summary.remainingOne")
                : L10n.F("state.summary.remainingMany", remaining));
        return text;
    }

    private static (string? Title, string? Description) AiOffer(IReadOnlyList<DeviceStateItem> items)
    {
        var attention = items.Where(i => i.Status is "warn" or "fail").Select(i => i.Title).ToHashSet();
        if (attention.Contains(GroupTitle(GroupId.Thermal)))
            return (L10n.T("state.ai.thermal.title"), L10n.T("state.ai.thermal.desc"));
        if (attention.Contains(GroupTitle(GroupId.Battery)))
            return (L10n.T("state.ai.battery.title"), L10n.T("state.ai.battery.desc"));
        if (attention.Contains(GroupTitle(GroupId.Storage)))
            return (L10n.T("state.ai.storage.title"), L10n.T("state.ai.storage.desc"));
        return (null, null);
    }

    private static List<DeviceFact> Facts(DeviceReport report)
    {
        var facts = new List<DeviceFact>();
        var os = string.Join(' ', new[] { report.Device.Os, report.Device.OsVersion }
            .Where(p => !string.IsNullOrWhiteSpace(p)));
        if (os.Length > 0) facts.Add(new DeviceFact(L10n.T("state.fact.system"), os));
        if (report.Results.TryGetValue("storage", out var storage) && !string.IsNullOrWhiteSpace(storage.Value))
            facts.Add(new DeviceFact(L10n.T("state.fact.storage"), storage.Value));
        var when = report.CollectedAt.LocalDateTime;
        facts.Add(new DeviceFact(L10n.T("state.fact.scan"),
            when.Date == DateTime.Today
                ? L10n.F("state.fact.today", when.ToString("HH:mm", CultureInfo.CurrentCulture))
                : when.ToString("dd-MM-yyyy HH:mm", CultureInfo.CurrentCulture)));
        return facts;
    }

    private static string TechnicalLine(string key, CheckResult check)
    {
        var status = check.Status.ToUpperInvariant();
        // No perfil Técnico o token cru é informação (orange, SM-A105FN,
        // release-keys). A tradução pertence às camadas simples; misturar as
        // duas tornava impossível comparar uma linha com o dump original.
        var value = check.Value?.Trim() ?? "";
        var detail = check.Detail?.Trim() ?? "";
        var text = value.Length == 0 ? detail
            : detail.Length == 0 || detail.Contains(value, StringComparison.OrdinalIgnoreCase) ? value
            : value + ", " + detail;
        return string.IsNullOrWhiteSpace(text) ? $"{key}  [{status}]" : $"{key}  {text}  [{status}]";
    }

    private static string DeviceName(DeviceReport report)
    {
        var name = DeviceNames.Full(report.Device);
        return name.Length > 0 ? name : L10n.T("state.device.unknown");
    }

    private static string ReportId(DeviceReport report)
    {
        var seed = (report.Device.Serial ?? "") + "|" + report.CollectedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return $"D-{Convert.ToHexString(hash, 0, 2)}-{Convert.ToHexString(hash, 2, 1)}";
    }

    private static int? BatteryPercent(DeviceStatePresentation state)
    {
        var battery = state.Items.FirstOrDefault(i => i.Title == GroupTitle(GroupId.Battery));
        if (battery is null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(battery.Summary, @"(\d{1,3})\s*%");
        if (!match.Success) return null;
        var pct = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return pct is >= 0 and <= 100 ? pct : null;
    }
}
