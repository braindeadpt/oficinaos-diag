using System.Globalization;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;
using OficinaDiag.Grading;

namespace OficinaDiag.Presentation;

public enum DeviceArea { Battery, Screen, Thermal, Storage, Performance, Network, CameraAudio, Sensors, Exterior, Security, System, Crashes, Apps }

/// <summary>Key é o nome técnico (só o perfil Técnico o vê). Value já vem em linguagem simples.</summary>
public sealed record AreaReading(string Key, string Label, string Value, string Status, string Note = "")
{
    /// <summary>
    /// Identificador inteiro (IMEI, série, SIM, endereços de rede). Só a página da área o mostra,
    /// a quem está ao computador: é preciso para garantias, operadoras e furtos. Value continua
    /// encurtado para o assistente e para tudo o resto.
    /// </summary>
    public string? FullIdentifier { get; init; }
}

/// <summary>Tone: "ok", "bar", "dark", "soft", "warn", "empty". Share vai de 0 a 1.</summary>
public sealed record AreaChartPart(string Label, double Share, string Value, string Tone);

/// <summary>Kind: "stack" (uma barra dividida, as partes somam 1) ou "bars" (uma barra por linha).</summary>
public sealed record AreaChart(string Kind, IReadOnlyList<AreaChartPart> Parts);

/// <summary>Status: "pass", "warn", "fail", "skipped", "info". Summary é a linha curta da lista; Headline é o título da página da área.</summary>
public sealed record DeviceAreaView(DeviceArea Area, string Title, string Status, string Summary,
    string Headline, string Explanation, IReadOnlyList<AreaReading> Readings, AreaChart? Chart, bool CanTest, int? Marker)
{
    /// <summary>O que o desenho do interior mostra; null quando a área não tem medições para ele.</summary>
    public DeviceXRay? XRay { get; init; }

    /// <summary>O que falta vê-se a olho: abre a inspeção, não os testes no telemóvel.</summary>
    public bool NeedsInspection => CanTest && !Readings.Any(r => r.Status == "skipped"
        && (r.Key.StartsWith("test.", StringComparison.Ordinal) || r.Key.StartsWith("sensor.", StringComparison.Ordinal)));
}

/// <summary>Valor medido numa peça: Share de 0 a 1 para o desenho, Text para o ecrã.</summary>
public sealed record XRayPart(double Share, string Text);

/// <summary>Medições desenhadas no interior do telemóvel. Uma peça sem medição fica a null.</summary>
public sealed record DeviceXRay(XRayPart? Charge, string ChargeCaption, XRayPart? ProcessorHeat, XRayPart? BatteryHeat);

/// <summary>Arruma as leituras do relatório por área do aparelho, em linguagem simples.</summary>
public static class DeviceAreasPresenter
{
    /// <summary>
    /// Chaves meta e internas: não são medições do aparelho e não entram em
    /// nenhuma área. logs.bugreport fica de fora só quando não correu (ver Build).
    /// </summary>
    private static readonly string[] HiddenPrefixes =
    [
        "grade.",    // nota calculada a partir das outras leituras
        "health.",   // pontuação calculada
        "suggest.",  // peças sugeridas, derivadas das falhas
        "tpl.",      // lista de serviço escolhida na loja
        "service.",  // entrega, orçamento e outros registos da loja
    ];

    private static readonly HashSet<string> HiddenKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "scan",          // estado da própria recolha
        "power.session", // contagem de amostras da bancada
        "perf.session",  // contagem de amostras do perfil
        "perf.workload", // confirmação de que o esforço correu
    };

    public static DeviceArea? AreaOf(string resultKey)
    {
        if (string.IsNullOrWhiteSpace(resultKey)) return null;
        if (HiddenKeys.Contains(resultKey) || HiddenPrefixes.Any(p => resultKey.StartsWith(p, StringComparison.Ordinal)))
            return null;

        switch (resultKey)
        {
            case "battery.temperature" or "battery.temp" or "power.temp" or "power.thermal"
                or "perf.thermal" or "logs.thermal" or "thermal.status":
                return DeviceArea.Thermal;
            case "test.screen" or "test.touch" or "test.edges" or "test.touchrate" or "test.brightness"
                or "sensor.multitouch" or "display" or "screen.specs" or "checklist.screen_visual":
                return DeviceArea.Screen;
            case "perf.battery" or "perf.current" or "perf.usb" or "checklist.charge_port":
                return DeviceArea.Battery;
            case "memory" or "perf.throttle" or "test.gpu":
                return DeviceArea.Performance;
            case "test.camera_front" or "test.camera_back" or "sensor.speaker" or "sensor.earpiece" or "sensor.mic"
                or "checklist.cameras" or "checklist.speaker" or "checklist.earpiece" or "checklist.mic":
                return DeviceArea.CameraAudio;
            case "sensors" or "test.gps" or "checklist.biometrics":
                return DeviceArea.Sensors;
            case "device.sim" or "device.telephony" or "device.baseband" or "device.wifi" or "device.bluetooth"
                or "checklist.sim_tray":
                return DeviceArea.Network;
            case "device.activation":
                return DeviceArea.Security;
            case "logs.crashes" or "logs.panics" or "logs.bugreport":
                return DeviceArea.Crashes;
        }

        bool Starts(string prefix) => resultKey.StartsWith(prefix, StringComparison.Ordinal);
        if (Starts("battery.") || Starts("power.") || Starts("usb.")) return DeviceArea.Battery;
        if (resultKey == "storage" || Starts("storage.")) return DeviceArea.Storage;
        if (Starts("sensor.")) return DeviceArea.Sensors;
        if (Starts("checklist.")) return DeviceArea.Exterior;
        if (Starts("security.audit.") || Starts("ios.apps.")) return DeviceArea.Apps;
        if (Starts("security.")) return DeviceArea.Security;
        return DeviceArea.System;
    }

    public static IReadOnlyList<DeviceAreaView> Build(DeviceReport report, DeviceStatePresentation state)
    {
        var secrets = Secrets(report);
        var byArea = new Dictionary<DeviceArea, List<AreaReading>>();
        List<AreaReading> ListFor(DeviceArea area) =>
            byArea.TryGetValue(area, out var list) ? list : byArea[area] = [];

        foreach (var (key, check) in report.SnapshotResults().OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (AreaOf(key) is not { } area) continue;
            // Sem consentimento o bugreport não é uma leitura em falta.
            if (key == "logs.bugreport" && check.Status == "skipped") continue;
            ListFor(area).Add(Reading(report, key, check, secrets));
        }

        if (CrashSource.Of(report) is { } source)
        {
            ListFor(DeviceArea.Crashes).Add(new AreaReading("logs.crashes.source", Label("logs.crashes.source"),
                L10n.F("area.value.crashsource", source.Name, source.Count, source.Read), "info"));
            if (source.LastSeen is { } last)
                ListFor(DeviceArea.Crashes).Add(new AreaReading("logs.crashes.last", Label("logs.crashes.last"), last, "info"));
        }

        // O scan por USB não corre os testes no ecrã: aparece como por testar.
        if (!report.Results.ContainsKey("test.touch") && !report.Results.ContainsKey("test.screen"))
            ListFor(DeviceArea.Screen).Add(new AreaReading("test.screen", Label("test.screen"),
                L10n.T("area.value.untested"), "skipped"));
        if (!byArea.ContainsKey(DeviceArea.Exterior))
            ListFor(DeviceArea.Exterior).Add(new AreaReading("checklist", L10n.T("area.reading.checklist"),
                L10n.T("area.value.untested"), "skipped"));

        var markers = Markers(report, state);
        var views = new List<DeviceAreaView>();
        foreach (var area in Enum.GetValues<DeviceArea>())
        {
            if (!byArea.TryGetValue(area, out var readings)) continue;
            var ordered = readings
                .OrderByDescending(r => Rank(r.Status))
                .ThenBy(r => Preference(r.Key))
                .ThenBy(r => r.Key, StringComparer.Ordinal)
                .ToList();
            var status = Combined(ordered);
            var (headline, summary, explanation) = Describe(report, area, status, ordered);
            views.Add(new DeviceAreaView(
                area,
                L10n.T("area.title." + area.ToString().ToLowerInvariant()),
                status,
                Clean(summary, secrets),
                Clean(headline, secrets),
                Clean(explanation, secrets),
                ordered,
                Chart(report, area),
                ordered.Any(r => r.Status == "skipped" && IsTestable(r.Key)),
                markers.TryGetValue(area, out var n) ? n : null) { XRay = XRay(report, area) });
        }
        return views;
    }

    public static IReadOnlyList<DeviceFact> Identity(DeviceReport report)
    {
        var secrets = Secrets(report);
        var facts = new List<DeviceFact>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                facts.Add(new DeviceFact(L10n.T("area.fact." + key),
                    key is "sim" or "id" ? DeviceValueText.Sentence(Clean(value, secrets)) : Clean(value, secrets)));
        }
        string? Measured(string key) =>
            report.Results.TryGetValue(key, out var c) && c.Status is not ("unavailable" or "skipped")
            && !string.IsNullOrWhiteSpace(c.Value)
                ? Value(report, key, c, secrets)
                : null;

        Add("model", DeviceNames.Full(report.Device));
        Add("memory", Measured("memory"));
        Add("storage", Measured("storage"));
        Add("system", string.Join(' ', new[] { report.Device.Os, report.Device.OsVersion }
            .Where(p => !string.IsNullOrWhiteSpace(p))));
        if (report.Results.TryGetValue("os.version", out var os) && os.Detail is { } osDetail)
        {
            var patch = Regex.Match(osDetail, @"patch (\d{4}-\d{2}-\d{2})");
            if (patch.Success) Add("patch", patch.Groups[1].Value);
        }
        Add("sim", Measured("device.sim"));
        if (report.Results.TryGetValue("device.sim", out var sim) && sim.Detail is { } simDetail)
        {
            var carrier = Regex.Match(simDetail, @"operadora: (.+)$");
            if (carrier.Success) Add("carrier", carrier.Groups[1].Value.Trim());
        }
        Add("id", Measured("identity.imei") ?? Measured("identity.serial")
            ?? (string.IsNullOrWhiteSpace(report.Device.Serial) ? null : EndsWith(report.Device.Serial!)));
        return facts;
    }

    /// <summary>Uma leitura feita, escrita como nas áreas. null quando não foi medida.</summary>
    public static string? ValueOf(DeviceReport report, string key) =>
        report.Results.TryGetValue(key, out var check) && check.Status is not ("unavailable" or "skipped")
        && !string.IsNullOrWhiteSpace(check.Value)
            ? Value(report, key, check, Secrets(report))
            : null;

    // ── Marcadores ──────────────────────────────────────────────────────

    /// <summary>Um marcador do ecrã Estado vai para a área da pior leitura do seu grupo.</summary>
    private static Dictionary<DeviceArea, int> Markers(DeviceReport report, DeviceStatePresentation state)
    {
        var result = new Dictionary<DeviceArea, int>();
        var items = state.Items.Where(i => i.Status is "warn" or "fail" && i.Zone is not null).ToList();
        foreach (var (item, marker) in items.Zip(state.Markers))
        {
            if (item.CauseKey is { } cause && AreaOf(cause) is { } own && result.TryAdd(own, marker.Number)) continue;
            if (!FunctionalTests.TryGroup(item.Key, out var group)) continue;
            var area = report.Results
                .Where(kv => kv.Value.Status == item.Status
                    && FunctionalTests.TryGroup(kv.Key, out var g) && g == group)
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => AreaOf(kv.Key))
                .FirstOrDefault(a => a is not null && !result.ContainsKey(a.Value));
            if (area is { } found) result[found] = marker.Number;
        }
        return result;
    }

    // ── Leituras ────────────────────────────────────────────────────────

    /// <summary>
    /// Os sensores em palavras de todos os dias. Os que o fabricante inventou e
    /// não se reconhecem contam-se, para a lista bater certo com o número.
    /// </summary>
    private static string SensorNames(string? detail)
    {
        var known = new List<string>();
        var others = 0;
        foreach (Match m in Regex.Matches(detail ?? "", @"(?:^|; )(\d+) ([^;]+)"))
        {
            var (type, name) = (m.Groups[1].Value, m.Groups[2].Value);
            var id = type switch
            {
                "1" or "2" or "4" or "5" or "6" or "8" or "9" or "10" or "17" or "18" or "19" or "21" or "22" or "27" => type,
                "11" or "15" or "20" => "rotation",
                _ when name.Contains("Grip", StringComparison.OrdinalIgnoreCase) => "grip",
                _ when name.Contains("Camera Light", StringComparison.OrdinalIgnoreCase) => "cameralight",
                _ when name.Contains("Motion Sensor", StringComparison.OrdinalIgnoreCase) => "motion",
                _ => null,
            };
            if (id is null) others++;
            else known.Add(L10n.T($"sensor.{id}"));
        }
        var text = string.Join(", ", known.GroupBy(n => n).Select(g => g.Count() > 1 ? L10n.F("sensor.times", g.Key, g.Count()) : g.Key));
        if (others == 0) return text;
        return text.Length == 0 ? L10n.F("sensor.others", others) : $"{text}, {L10n.F("sensor.others", others)}";
    }

    private static AreaReading Reading(DeviceReport report, string key, CheckResult check, IReadOnlyList<string> secrets)
    {
        var status = check.Status is "pass" or "warn" or "fail" or "skipped" ? check.Status : "info";
        var note = report.ChecklistNotes.TryGetValue(key, out var written) ? written
            : key == "sensors" && check.Status == "info" ? SensorNames(check.Detail) : "";
        return new AreaReading(key, Label(key), Clean(Value(report, key, check, secrets), secrets),
            status, Clean(note, secrets))
        {
            FullIdentifier = check.Status is not ("unavailable" or "skipped") && check.Value?.Trim() is { Length: > 0 } raw
                && raw != "—" && IsIdentifier(key, raw) ? raw : null,
        };
    }

    /// <summary>Nome de uma leitura na língua da interface.</summary>
    public static string Label(string key)
    {
        var full = "area.reading." + key;
        var text = L10n.T(full);
        return text == full ? L10n.T("area.reading.other") : text;
    }

    /// <summary>Valor de uma leitura em linguagem simples e na língua da interface.</summary>
    internal static string Value(DeviceReport report, string key, CheckResult check, IReadOnlyList<string> secrets)
    {
        if (check.Status == "unavailable") return L10n.T("area.value.notshown");
        var raw = check.Value?.Trim() ?? "";
        if (key == "battery.swap") return L10n.T("area.value.swapped");
        if (key.StartsWith("checklist.", StringComparison.Ordinal))
            return L10n.T(check.Status switch
            {
                "pass" => "area.value.good",
                "warn" or "fail" => "area.value.defect",
                "info" => "area.value.na",
                _ => "area.value.untested",
            });
        if (raw.Length == 0 || raw == "—") return StatusWord(check.Status);
        // Sem teste não há conclusão: estes textos dizem «sim», «desligado» ou «anulado».
        if (check.Status == "skipped" && key is ("device.activation" or "security.root" or "security.oemunlock"
            or "security.warranty" or "security.selinux" or "security.crypto")) return StatusWord(check.Status);
        if (IsIdentifier(key, raw)) return EndsWith(raw);
        return Clean(Translate(report, key, check, raw) ?? Fallback(key, check, raw), secrets);
    }

    private static string? Translate(DeviceReport report, string key, CheckResult check, string raw)
    {
        var lower = raw.ToLowerInvariant();
        Match m;
        switch (key)
        {
            case "battery.current" when Regex.IsMatch(raw, @"^-?\d+ mA$"):
                return raw;
            case "battery.current" when (m = Regex.Match(raw, @"^(-?\d+) mA — a (des)?carregar$")).Success:
                return $"{m.Groups[1].Value} mA, "
                    + L10n.T(m.Groups[2].Success ? "area.value.discharging" : "area.value.charging");
            case "battery.capacity" or "battery.health" when Percent(raw) is { } pct:
                return L10n.F("area.unit.percent", Number(pct));
            case "battery.level" when Percent(raw) is { } level:
                return L10n.F("area.unit.percent", Number(level));
            case "battery.health":
                return lower switch
                {
                    "good" => L10n.T("area.value.battery.good"),
                    "overheat" => L10n.T("area.value.battery.overheat"),
                    "dead" => L10n.T("area.value.battery.dead"),
                    "over-voltage" => L10n.T("area.value.battery.overvoltage"),
                    "failure" => L10n.T("area.value.battery.failure"),
                    _ => null,
                };
            case "battery.status":
                return lower switch
                {
                    "a carregar" or "charging" => L10n.T("area.value.charging"),
                    "a descarregar" or "discharging" => L10n.T("area.value.discharging"),
                    "sem carga" => L10n.T("area.value.notcharging"),
                    "cheia" or "full" => L10n.T("area.value.full"),
                    _ => null,
                };
            case "battery.temperature" or "battery.temp" or "power.temp" when FirstNumber(raw) is { } t:
                return L10n.F("area.unit.celsius", Number(t));
            case "battery.technology" when L10n.Current == "pt":
                return DeviceValueText.Simple(key, raw);
            case "power.charge" when !raw.Any(char.IsDigit):
                return StatusWord(check.Status);
            case "battery.voltage" when FirstNumber(raw) is { } volts:
                return L10n.F("area.unit.volt", Number(volts > 100 ? Math.Round(volts / 1000, 2) : volts));
            case "power.thermal" when (m = Regex.Match(raw, @"célula ([+\-]?[\d.,]+) °C, SoC ([+\-]?[\d.,]+) °C")).Success:
                return L10n.F("area.value.rise", m.Groups[1].Value, m.Groups[2].Value);
            case "perf.thermal" when Temperatures(raw) is { Count: > 0 } peaks:
                return string.Join(", ", peaks.Select(p => L10n.F(p.Key, Number(p.Celsius))));
            case "perf.throttle" when (m = Regex.Match(raw, @"~(\d+)\D+~(\d+) MHz")).Success:
                return L10n.F("area.value.mhz", m.Groups[1].Value, m.Groups[2].Value);
            case "perf.battery" when (m = Regex.Match(raw, @"([\d.,]+)% em ([\d.,]+) min")).Success:
                return L10n.F("area.value.drain", m.Groups[1].Value, m.Groups[2].Value);
            case "perf.current" when (m = Regex.Match(raw, @"≈(-?\d+) mA")).Success:
                return m.Groups[1].Value + " mA";
            case "usb.stability" or "perf.usb":
                if ((m = Regex.Match(raw, @"^(\d+) desconex")).Success)
                    return L10n.F("area.value.drops", m.Groups[1].Value);
                return check.Status == "pass" ? L10n.T("area.value.stable") : null;
            case "power.resistance" when (m = Regex.Match(raw, @"^(\d+) mV")).Success:
                return L10n.F("area.value.sag", m.Groups[1].Value);
            case "storage":
                if (StorageSizes(raw) is { } sizes)
                    return L10n.F("area.value.freeof", Gigabytes(sizes.Free), Gigabytes(sizes.Total));
                if (UsedPercent(raw) is { } used) return L10n.F("area.value.used", Number(used));
                return null;
            case "storage.wear" when raw.StartsWith("perto do fim", StringComparison.Ordinal):
                return L10n.T("area.value.wear.near");
            case "storage.wear" when raw == "reserva normal":
                return L10n.T("area.value.wear.normal");
            case "thermal.status":
                return raw switch
                {
                    "sem aviso" => L10n.T("area.value.heat.none"),
                    "calor moderado" => L10n.T("area.value.heat.some"),
                    "calor excessivo" => L10n.T("area.value.heat.high"),
                    _ => null,
                };
            case "storage.wear" when (m = Regex.Match(raw, @"(\d+)% de vida")).Success:
                return L10n.F("area.value.wear", m.Groups[1].Value);
            case "memory" when FirstNumber(raw) is { } gb:
                return Gigabytes(gb);
            case "display" when (m = Regex.Match(raw, @"^(\d+)x(\d+)$")).Success:
                return $"{m.Groups[1].Value} x {m.Groups[2].Value}";
            case "sensors" when (m = Regex.Match(raw, @"^(\d+)")).Success:
                return L10n.F("area.value.detected", m.Groups[1].Value);
            case "device.sim":
                return string.Join(", ", raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(SimState).Distinct());
            case "device.baseband":
                // Com dois cartões o telemóvel repete a mesma versão.
                return string.Join(", ", raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct());
            case "device.telephony":
                return L10n.T(lower.Contains("wi-fi only") || lower.Contains("wifi only")
                    ? "area.value.wifionly" : "area.value.mobile");
            case "device.activation":
                return L10n.T(raw == "Activated" ? "area.value.activated" : "area.value.notactivated");
            case "security.bootloader":
                return lower switch
                {
                    "green" or "locked" => L10n.T("area.value.boot.locked"),
                    "orange" or "unlocked" => L10n.T("area.value.boot.unlocked"),
                    "yellow" => L10n.T("area.value.boot.custom"),
                    "red" => L10n.T("area.value.boot.failed"),
                    _ => StatusWord(check.Status),
                };
            case "security.build":
                return lower.Contains("test-keys") ? L10n.T("area.value.build.test")
                    : lower.Contains("dev-keys") ? L10n.T("area.value.build.test")
                    : lower.Contains("release-keys") ? L10n.T("area.value.build.release")
                    : StatusWord(check.Status);
            case "security.selinux":
                return L10n.T(lower == "enforcing" ? "area.value.on" : "area.value.off");
            case "security.crypto":
                return L10n.T(lower == "encrypted" ? "area.value.on" : "area.value.off");
            case "security.password":
                return lower is "true" or "1" or "yes" ? L10n.T("area.value.yes")
                    : lower is "false" or "0" or "no" ? L10n.T("area.value.no") : null;
            case "security.accounts":
                if ((m = Regex.Match(raw, @"^(\d+) conta")).Success) return L10n.F("area.value.accounts", m.Groups[1].Value);
                return check.Status == "pass" ? L10n.T("area.value.noaccounts") : L10n.T("area.value.confirm");
            case "security.findmy":
                return check.Status == "skipped" ? L10n.T("area.value.confirm") : null;
            case "security.mdm":
                return check.Status switch
                {
                    "pass" when raw == AndroidDecisions.CorujaOwner => L10n.T("area.value.coruja"),
                    "pass" => L10n.T("area.value.unmanaged"),
                    "warn" or "fail" => L10n.T("area.value.managed"),
                    _ => L10n.T("area.value.confirm"),
                };
            case "security.root":
                return L10n.T(check.Status == "pass" ? "area.value.no" : "area.value.yes");
            case "security.oemunlock":
                return L10n.T(check.Status == "pass" ? "area.value.boot.locked" : "area.value.boot.unlocked");
            case "security.warranty":
                return L10n.T(check.Status == "pass" ? "area.value.intact" : "area.value.voided");
            case "logs.crashes":
                if ((m = Regex.Match(raw, @"^falhas de aplicações: (\d+); bloqueios de aplicações \(ANR\): (\d+); falhas de sistema: (\d+)$")).Success
                    || (m = Regex.Match(raw, @"^(\d+) app crashes?, (\d+) ANRs?, (\d+) de sistema$")).Success)
                    return L10n.F("area.value.crashes", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                if ((m = Regex.Match(raw, @"^falhas de aplicações: (\d+); encerramentos por memória: (\d+)$")).Success
                    || (m = Regex.Match(raw, @"^(\d+) apps?, (\d+) jetsam$")).Success)
                    return L10n.F("area.value.crashes.ios", m.Groups[1].Value, m.Groups[2].Value);
                if ((m = Regex.Match(raw, @"^(?:falhas de aplicações: )?(\d+)")).Success)
                    return L10n.F("area.value.crashes.apps", m.Groups[1].Value);
                return null;
            case "logs.thermal":
                return L10n.T("area.value.recorded");
            case "logs.bugreport":
                return StatusWord(check.Status);
            case "security.audit.verifier":
                return check.Status == "pass" ? L10n.T("area.value.on")
                    : check.Status == "warn" ? L10n.T("area.value.off") : L10n.T("area.value.notread");
            case "ios.apps.top":
                return raw.Replace(" — ", ", ");
            case "ios.apps.space" or "ios.apps.count":
                return check.Status == "skipped" ? L10n.T("area.value.notread") : raw;
        }
        if (key.StartsWith("security.audit.", StringComparison.Ordinal))
        {
            if (check.Status == "skipped") return L10n.T("area.value.notread");
            if ((m = Regex.Match(raw, @"^(\d+)")).Success) return L10n.F("area.value.apps", m.Groups[1].Value);
            return check.Status == "pass" ? L10n.F("area.value.apps", "0") : null;
        }
        return null;
    }

    /// <summary>
    /// Texto sem regra própria. Os testes já vêm traduzidos da recolha; o resto
    /// só passa em bruto quando não tem palavras numa língua que não a da interface.
    /// </summary>
    private static string Fallback(string key, CheckResult check, string raw)
    {
        // «sim» ou «ok» soltos não dizem nada: diz-se o resultado.
        if (raw.ToLowerInvariant() is "sim" or "yes" or "ok" or "não" or "no") return StatusWord(check.Status);
        if (key.StartsWith("test.", StringComparison.Ordinal) || key.StartsWith("sensor.", StringComparison.Ordinal)
            || key.StartsWith("identity.", StringComparison.Ordinal)
            || key is "os.version" or "device.baseband" or "screen.specs" or "battery.charger" or "battery.mfg"
                or "battery.cycles" or "battery.capacity_learned" or "battery.charge_now" or "power.charge"
                or "power.resistance" or "logs.panics" or "battery.technology")
        {
            return raw;
        }
        return L10n.Current is "pt" or "xx" ? DeviceValueText.Simple(key, raw) ?? raw : StatusWord(check.Status);
    }

    private static string SimState(string token) => L10n.T(token.ToUpperInvariant() switch
    {
        "READY" or "LOADED" => "area.value.sim.ready",
        "ABSENT" or "NO_SIM" or "NOSIM" => "area.value.sim.none",
        "PIN_REQUIRED" or "PINLOCKED" => "area.value.sim.pin",
        "PUK_REQUIRED" or "PUKLOCKED" => "area.value.sim.puk",
        "NETWORK_LOCKED" or "CARD_RESTRICTED" => "area.value.sim.locked",
        "PERM_DISABLED" => "area.value.sim.disabled",
        "NOT_READY" or "NOTREADY" => "area.value.sim.notready",
        _ => "area.value.sim.unknown",
    });

    internal static string StatusWord(string status) => L10n.T(status switch
    {
        "pass" => "area.value.ok",
        "warn" => "area.value.review",
        "fail" => "area.value.failed",
        "skipped" => "area.value.untested",
        _ => "area.value.recorded",
    });

    // ── Textos da área ──────────────────────────────────────────────────

    private static (string Headline, string Summary, string Explanation) Describe(
        DeviceReport report, DeviceArea area, string status, IReadOnlyList<AreaReading> readings)
    {
        var culprit = readings[0];
        // O registo completo só diz «a rever»; as contagens dizem o que se passou.
        if (culprit is { Key: "logs.bugreport", Status: "warn" }
            && readings.FirstOrDefault(r => r is { Key: "logs.crashes", Status: "warn" }) is { } counted)
            culprit = counted;
        var bad = culprit.Status is "warn" or "fail";
        AreaReading? Find(params string[] keys) => keys
            .Select(k => readings.FirstOrDefault(r => r.Key == k
                && report.Results.TryGetValue(k, out var c) && c.Status is not ("unavailable" or "skipped")))
            .FirstOrDefault(r => r is not null);
        (string, string, string) Text(string headline, string summary, string? explain = null) =>
            (headline, summary, explain is null ? "" : L10n.T(explain));

        // Uma anomalia fala primeiro; só depois a medição habitual da área.
        if (bad)
        {
            var key = culprit.Key;
            if (key == "battery.capacity" && Percent(report.Results[key].Value) is not null) return Capacity(culprit);
            if (key == "battery.cycles")
            {
                // Na lista, um número sozinho não diz que são ciclos.
                var used = L10n.F("area.headline.cycles", culprit.Value);
                return Text(used, used, "area.explain.cycles");
            }
            if (key == "power.charge")
                return Text(L10n.T("area.headline.charge"), L10n.T("area.headline.charge"), "area.explain.port");
            if (key == "checklist.charge_port")
                return Text(L10n.T("area.headline.port"), L10n.T("area.headline.port"), "area.explain.port");
            if (key is "usb.stability" or "perf.usb")
                return Text(L10n.T("area.headline.usb"), culprit.Value, "area.explain.port");
            if (key is "battery.temperature" or "battery.temp" or "power.temp")
                return Text(L10n.F("area.headline.batterytemp", culprit.Value), culprit.Value, "area.explain.hot");
            if (key == "security.accounts")
                return Text(L10n.T("area.headline.accounts"), culprit.Value, "area.explain.accounts");
            if (key == "security.mdm")
                return Text(L10n.T("area.headline.mdm"), culprit.Value, "area.explain.mdm");
            if (key == "device.activation")
                return Text(L10n.T("area.headline.activation"), culprit.Value, "area.explain.activation");
            if (key == "device.sim")
                return Text(L10n.F("area.headline.sim", culprit.Value), culprit.Value, "area.explain.sim");
            if (key == "logs.crashes" && CrashSource.Of(report) is { } source)
            {
                var failing = L10n.F("area.headline.crashsource", source.Name);
                return Text(failing, failing, "area.explain.crashsource");
            }
            if (key == "logs.panics")
                return Text(L10n.F("area.headline.panics", culprit.Value), culprit.Value, "area.explain.panics");
            var headline = L10n.F("area.headline.reading", culprit.Label, culprit.Value);
            // Na lista já se lê o nome da área: a linha curta diz logo o que se mediu.
            var vague = culprit.Value == StatusWord(culprit.Status) || culprit.Value == L10n.T("area.value.defect");
            return Text(headline, vague ? headline : culprit.Value, area switch
            {
                DeviceArea.Screen => "area.explain.screen",
                DeviceArea.Exterior => "area.explain.exterior",
                DeviceArea.Thermal => "area.explain.hot",
                DeviceArea.Apps => "area.explain.apps",
                _ => null,
            });
        }

        if (area == DeviceArea.Screen && status == "skipped")
            return Text(L10n.T("area.headline.screen.untested"), L10n.T("area.value.untested"), "area.explain.untested");
        if (area == DeviceArea.Exterior && status == "skipped")
            return Text(L10n.T("area.headline.exterior.untested"), L10n.T("area.value.untested"), "area.explain.exterior.untested");

        switch (area)
        {
            case DeviceArea.Battery when Find("battery.capacity") is { } capacity && Percent(report.Results[capacity.Key].Value) is not null:
                return Capacity(capacity);
            case DeviceArea.Battery when Find("battery.level") is { } level:
                return Text(L10n.F("area.headline.level", level.Value), L10n.F("area.summary.level", level.Value));
            case DeviceArea.Thermal when Find("battery.temperature", "battery.temp", "power.temp") is { } temp:
                return Text(L10n.F("area.headline.batterytemp", temp.Value), temp.Value);
            case DeviceArea.Storage when Find("storage") is { } storage:
                return Text(L10n.F("area.headline.storage", storage.Value), storage.Value,
                    UsedShare(report) >= 0.85 ? "area.explain.storage.full" : null);
            case DeviceArea.Performance when Find("memory") is { } memory:
                return Text(L10n.F("area.headline.memory", memory.Value), memory.Value);
            case DeviceArea.Sensors when status == "info" && Find("sensors") is { } sensors
                && FirstNumber(sensors.Value) is { } detected:
                return Text(L10n.F("area.headline.reading", sensors.Label, Number(detected)), sensors.Value);
            case DeviceArea.System when Find("os.version") is { } os:
                return Text(L10n.F("area.headline.system", os.Value), os.Value);
        }

        var measured = readings.FirstOrDefault(r => r.Status == status
            && report.Results.TryGetValue(r.Key, out var c) && c.Status != "unavailable") ?? culprit;
        var text = status == "skipped"
            ? L10n.F("area.headline.missing", measured.Label)
            : L10n.F("area.headline.reading", measured.Label, measured.Value);
        return Text(text, status == "skipped" ? L10n.T("area.value.untested") : measured.Value);

        (string, string, string) Capacity(AreaReading reading)
        {
            var pct = Percent(report.Results[reading.Key].Value);
            return Text(L10n.F("area.headline.capacity", reading.Value), L10n.F("area.summary.capacity", reading.Value),
                pct >= 80 ? "area.explain.capacity.good"
                : pct >= 60 ? "area.explain.capacity.fair"
                : "area.explain.capacity.poor");
        }
    }

    // ── Gráficos ────────────────────────────────────────────────────────

    private static AreaChart? Chart(DeviceReport report, DeviceArea area)
    {
        CheckResult? Measured(string key) =>
            report.Results.TryGetValue(key, out var c) && c.Status is not ("unavailable" or "skipped") ? c : null;
        AreaChartPart Part(string label, double share, double pct, string tone) =>
            new(L10n.T(label), share, L10n.F("area.unit.percent", Number(Math.Round(pct, 1))), tone);

        switch (area)
        {
            case DeviceArea.Battery:
                if (Percent(Measured("battery.capacity")?.Value) is not { } capacity) return null;
                var now = Math.Clamp(capacity / 100, 0, 1);
                return new AreaChart("stack",
                [
                    Part("area.chart.capacity", now, capacity, capacity >= 80 ? "ok" : "warn"),
                    Part("area.chart.lost", 1 - now, (1 - now) * 100, "empty"),
                ]);
            case DeviceArea.Storage:
                if (Measured("storage") is not { } storage) return null;
                if (StorageSizes(storage.Value) is { } sizes)
                {
                    var used = sizes.Total - sizes.Free;
                    var share = used / sizes.Total;
                    return new AreaChart("stack",
                    [
                        new(L10n.T("area.chart.used"), share, Gigabytes(Math.Round(used, 1)),
                            share >= 0.85 ? "warn" : "bar"),
                        new(L10n.T("area.chart.free"), 1 - share, Gigabytes(sizes.Free), "empty"),
                    ]);
                }
                if (UsedPercent(storage.Value) is not { } pctUsed) return null;
                return new AreaChart("stack",
                [
                    Part("area.chart.used", pctUsed / 100, pctUsed, pctUsed >= 85 ? "warn" : "bar"),
                    Part("area.chart.free", 1 - pctUsed / 100, 100 - pctUsed, "empty"),
                ]);
            case DeviceArea.Thermal:
                var sensors = new List<(string Label, double Celsius, string Status)>();
                foreach (var key in new[] { "battery.temperature", "battery.temp", "power.temp" })
                    if (Measured(key) is { } c && c.Value?.Contains('°') == true && FirstNumber(c.Value) is { } t)
                        sensors.Add((Label(key), t, c.Status));
                if (Measured("perf.thermal") is { } perf)
                    foreach (var peak in Temperatures(perf.Value ?? ""))
                        sensors.Add((L10n.T(peak.Key + ".label"), peak.Celsius, perf.Status));
                if (sensors.Count == 0) return null;
                var max = Math.Max(90, sensors.Max(s => s.Celsius));
                return new AreaChart("bars", sensors.Select(s => new AreaChartPart(s.Label,
                    Math.Clamp(s.Celsius / max, 0, 1), L10n.F("area.unit.celsius", Number(s.Celsius)),
                    s.Status is "warn" or "fail" ? "warn" : "bar")).ToList());
            default:
                return null;
        }
    }

    /// <summary>Bateria: a carga de agora ou, sem ela, a capacidade. Temperatura: o calor em cada peça.</summary>
    internal static DeviceXRay? XRay(DeviceReport report, DeviceArea area)
    {
        string? Measured(string key) =>
            report.Results.TryGetValue(key, out var c) && c.Status is not ("unavailable" or "skipped") ? c.Value : null;

        if (area == DeviceArea.Battery)
        {
            var level = Percent(Measured("battery.level"));
            if ((level ?? Percent(Measured("battery.capacity"))) is not { } pct) return null;
            return new DeviceXRay(
                new XRayPart(Math.Clamp(pct / 100, 0, 1), L10n.F("area.unit.percent", Number(Math.Round(pct)))),
                L10n.T(level is null ? "area.xray.capacity" : "area.xray.charge"), null, null);
        }
        if (area != DeviceArea.Thermal) return null;

        double? processor = null, battery = null;
        foreach (var (key, celsius) in Temperatures(Measured("perf.thermal") ?? ""))
            if (key == "area.value.soc") processor = celsius;
            else battery = celsius;
        // O pico em esforço diz mais do que a temperatura em repouso.
        foreach (var key in new[] { "battery.temperature", "battery.temp", "power.temp" })
            if (battery is null && Measured(key) is { } text && text.Contains('°')) battery = FirstNumber(text);
        if (processor is null && battery is null) return null;
        return new DeviceXRay(null, "", Heat(processor, 45, 70), Heat(battery, 36, 50));
    }

    /// <summary>Sem brilho até «cool», brilho máximo a partir de «hot».</summary>
    private static XRayPart? Heat(double? celsius, double cool, double hot) => celsius is { } t
        ? new XRayPart(Math.Clamp((t - cool) / (hot - cool), 0, 1), L10n.F("area.unit.celsius", Number(Math.Round(t))))
        : null;

    // ── Números ─────────────────────────────────────────────────────────

    private static double? Parse(string digits) =>
        double.TryParse(digits.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    internal static double? FirstNumber(string? text) =>
        text is not null && Regex.Match(text, @"-?\d+(?:[.,]\d+)?") is { Success: true } m ? Parse(m.Value) : null;

    /// <summary>Só uma percentagem isolada: texto com palavras não serve de medição.</summary>
    internal static double? Percent(string? text) =>
        text is not null && Regex.Match(text.Trim(), @"^(\d{1,3}(?:[.,]\d+)?)\s*%$") is { Success: true } m
            ? Parse(m.Groups[1].Value) : null;

    private static double? UsedPercent(string? text) =>
        text is not null
        && Regex.Match(text.Trim(), @"^(\d{1,3}(?:[.,]\d+)?)\s*%(?:\s*(?:usado|used))?$", RegexOptions.IgnoreCase)
            is { Success: true } m && Parse(m.Groups[1].Value) is { } pct && pct <= 100
            ? pct : null;

    private static (double Free, double Total)? StorageSizes(string? text)
    {
        if (text is null) return null;
        var m = Regex.Match(text, @"^\s*(\d+(?:[.,]\d+)?) GB (?:livres|free) (?:de|of) (\d+(?:[.,]\d+)?) GB\s*$");
        return m.Success && Parse(m.Groups[1].Value) is { } free && Parse(m.Groups[2].Value) is { } total
            && total > 0 && free <= total ? (free, total) : null;
    }

    internal static double? UsedShare(DeviceReport report)
    {
        if (!report.Results.TryGetValue("storage", out var c) || c.Status is "unavailable" or "skipped") return null;
        if (StorageSizes(c.Value) is { } sizes) return (sizes.Total - sizes.Free) / sizes.Total;
        return UsedPercent(c.Value) / 100;
    }

    private static List<(string Key, double Celsius)> Temperatures(string text)
    {
        var list = new List<(string, double)>();
        foreach (var (pattern, key) in new[] { ("SoC", "area.value.soc"), ("célula", "area.value.cell") })
        {
            var m = Regex.Match(text, pattern + @" pico (\d+(?:[.,]\d+)?)\s*°C");
            if (m.Success && Parse(m.Groups[1].Value) is { } t) list.Add((key, t));
        }
        return list;
    }

    private static string Gigabytes(double value) => Number(value) + (L10n.Current == "fr" ? " Go" : " GB");

    private static string Number(double value)
    {
        var text = value.ToString("0.##", CultureInfo.InvariantCulture);
        return L10n.Current == "en" ? text : text.Replace('.', ',');
    }

    // ── Privacidade e limpeza do texto ──────────────────────────────────

    private static bool IsIdentifier(string key, string raw) =>
        key is "identity.imei" or "identity.serial" or "identity.iccid" or "battery.serial"
        || (key is "device.wifi" or "device.bluetooth")
            && raw.ToLowerInvariant() is not ("sim" or "yes" or "não" or "no" or "ok");

    private static string EndsWith(string value) =>
        L10n.F("area.value.endswith", value.Length <= 4 ? "****" : value[^4..]);

    internal static IReadOnlyList<string> Secrets(DeviceReport report)
    {
        var secrets = new List<string?> { report.Device.Serial };
        foreach (var (key, check) in report.SnapshotResults())
        {
            if (key is "identity.imei" or "identity.serial" or "identity.iccid" or "battery.serial"
                or "battery.swap" or "device.wifi" or "device.bluetooth")
                secrets.Add(check.Value);
        }
        return secrets.Where(s => s is { Length: > 4 }).Select(s => s!.Trim()).Distinct().ToList();
    }

    /// <summary>Tira identificadores inteiros e os caracteres que o texto visível não usa.</summary>
    internal static string Clean(string text, IReadOnlyList<string> secrets)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var secret in secrets)
            text = text.Replace(secret, secret[^4..], StringComparison.OrdinalIgnoreCase);
        text = Regex.Replace(text, @"\d{14,22}", m => m.Value[^4..]);
        text = Regex.Replace(text, @"\s*[\u2014\u2013\u00B7\u2022]\s*|\s*[\u2192\u2194]\s*", ", ");
        text = text.Replace('−', '-').Replace("!", "").Replace("…", "...");
        text = Regex.Replace(text, @"[\uD800-\uDFFF\u2190-\u21FF\u2600-\u27BF\uFE0F]", "");
        return text.Trim(' ', ',');
    }

    // ── Ordem ───────────────────────────────────────────────────────────

    internal static int Rank(string status) => status switch
    {
        "fail" => 4,
        "warn" => 3,
        "skipped" => 2,
        "pass" => 1,
        _ => 0,
    };

    private static int Preference(string key) => key switch
    {
        "battery.capacity" or "storage" or "memory" or "os.version" or "device.sim" => 0,
        "battery.health" => 1,
        _ => 2,
    };

    private static string Combined(IReadOnlyList<AreaReading> readings) =>
        readings.MaxBy(r => Rank(r.Status))!.Status;

    private static bool IsTestable(string key) =>
        key.StartsWith("test.", StringComparison.Ordinal)
        || key.StartsWith("sensor.", StringComparison.Ordinal)
        || key.StartsWith("checklist", StringComparison.Ordinal);
}
