using OficinaDiag.Devices;

namespace OficinaDiag.Grading;

/// <summary>Um item do checklist físico — o que o USB não vê, o técnico marca.</summary>
/// <param name="Weight">0 = cosmético (teto B) · 1 = funcional (teto C) · 2 = crítico (teto D)</param>
public sealed record ChecklistItem(string Key, string LabelPt, string LabelEn, int Weight);

/// <summary>Resultado do grading — grau, razões legíveis, peças sugeridas e frase de fecho.</summary>
public sealed class GradeResult
{
    public required string Grade { get; init; } // A | B | C | D | —
    public required IReadOnlyList<string> Reasons { get; init; }
    public required IReadOnlyList<string> Parts { get; init; }
    public required string Verdict { get; init; }
    public required int TotalTests { get; init; }
    public required int TestedCount { get; init; }
    public required int PassedCount { get; init; }
    public required bool Provisional { get; init; }
}

/// <summary>
/// Grade de retoma A–D a partir dos checks do relatório — regras fixas,
/// sem IA, para o veredicto ser reproduzível e defensável numa disputa.
/// Report strings ficam em PT (chegam ao relatório HTML/PDF da loja).
/// </summary>
public static class Grader
{
    /// <summary>Checklist físico partilhado entre o diálogo e o grader.</summary>
    public static readonly ChecklistItem[] ChecklistItems =
    [
        new("checklist.frame", "Moldura / corpo (empenos, mossas)", "Frame / body (bends, dents)", 1),
        new("checklist.backglass", "Vidro traseiro", "Back glass", 1),
        new("checklist.screen_visual", "Ecrã (riscos ou manchas visíveis)", "Screen (visible scratches or marks)", 1),
        new("checklist.buttons", "Botões de ligar e de volume", "Power and volume buttons", 1),
        new("checklist.sim_tray", "Gaveta SIM", "SIM tray", 0),
        new("checklist.charge_port", "Porta de carga (folga, pinos, corrosão)", "Charging port (play, pins, corrosion)", 1),
        new("checklist.speaker", "Altifalante", "Loudspeaker", 1),
        new("checklist.earpiece", "Auricular (chamada ao ouvido)", "Earpiece (call to ear)", 1),
        new("checklist.biometrics", "Face ID / Touch ID / leitor", "Face ID / Touch ID / reader", 1),
        new("checklist.cameras", "Câmaras (lente riscada, foco)", "Cameras (scratched lens, focus)", 1),
        new("checklist.liquid", "Sinais de líquido / humidade", "Liquid / moisture signs", 2),
        new("checklist.mic", "Microfone", "Microphone", 1),
    ];

    /// <summary>Locks que inviabilizam revenda — teto D imediato.</summary>
    private static readonly string[] HardLocks =
    [
        "security.mdm", "device.activation",
    ];

    /// <summary>
    /// Checks sem os quais não há base para um grau — se o scan falhou antes
    /// de ler qualquer um destes, o relatório fica sem grau ("—").
    /// </summary>
    private static readonly string[] CriticalChecks =
    [
        "battery.capacity", "battery.health", "identity.imei", "security.bootloader",
    ];

    public static GradeResult Compute(DeviceReport r)
    {
        var reasons = new List<string>();
        var parts = new List<string>();
        var assessment = FunctionalTests.Assess(r);
        // Warn/fail do checklist físico já têm pesos próprios nas regras
        // específicas abaixo; por isso as anomalias do piso genérico vêm só
        // dos testes do scan, para uma avaria cosmética não virar falha
        // funcional. A cobertura continua a vir do assessment inteiro: um
        // item físico «skipped» é mesmo uma avaliação em falta e mantém a
        // nota provisória — só não é contado como falha funcional do scan.
        var scanEntries = assessment.Entries
            .Where(e => !e.Key.StartsWith("checklist.", StringComparison.Ordinal)
                && !FunctionalTests.IsMeasurementLimitation(e.Key, e.Status))
            .ToList();
        var functional = GradeCalculator.Function(new FunctionGradeInput(
            assessment.TotalTests,
            assessment.TestedCount,
            scanEntries.Count(e => e.Status == "warn"),
            scanEntries.Count(e => e.Status == "fail"),
            scanEntries.Count(e => FunctionalTests.IsCritical(e.Key, e.Status))));
        // 0=A 1=B 2=C 3=D — o grau final é o pior teto encontrado
        var ceiling = 0;
        void Cap(int level, string reason)
        {
            if (level > ceiling) ceiling = level;
            reasons.Add(reason);
        }

        string? Val(string key) =>
            r.Results.TryGetValue(key, out var c) ? DeviceValueText.Simple(key, c.Value) : null;
        string? Stat(string key) =>
            r.Results.TryGetValue(key, out var c) ? c.Status : null;

        // ── bloqueios: o que decide compra de usados ─────────────────────
        foreach (var key in HardLocks)
        {
            var s = Stat(key);
            if (s is "fail" or "warn")
                Cap(3, $"{ReasonLabel(key)}: {Val(key)}");
        }
        if (Stat("security.accounts") is "warn")
            Cap(2, $"conta(s) ativas ({Val("security.accounts")}) — desvincular antes de vender (FRP dispara num reset)");
        if (Stat("security.warranty") is "fail")
            Cap(2, "Knox/warranty bit queimado — fabricante recusa garantia");
        if (Stat("security.bootloader") is "warn" || Stat("security.root") is "warn" || Stat("security.oemunlock") is "warn")
            Cap(2, "software modificado / bootloader desbloqueado — afeta garantia e retoma");
        // Lock de operadora: revender exige desbloqueio de rede — condiciona,
        // não inviabiliza (PIN/PUK do cartão do cliente não pesa).
        if (Stat("device.sim") is "fail")
            Cap(2, $"lock de operadora ({Val("device.sim")}) — revender exige desbloqueio de rede");

        // ── bateria: o componente que mais se vende ──────────────────────
        var cap = ParsePct(Val("battery.capacity"));
        var capText = cap is { } c ? $"{c}%" : Val("battery.capacity") ?? "?";
        if (Stat("battery.capacity") is "fail" || cap is < 60)
        {
            Cap(3, $"bateria a {capText} — abaixo do mínimo vendável");
            parts.Add("bateria");
        }
        else if (Stat("battery.capacity") is "warn" || cap is < 80)
        {
            Cap(2, $"bateria a {capText} — substituição recomendada");
            parts.Add("bateria");
        }
        // Relatórios antigos de iOS só têm battery.health — mantém a
        // severidade equivalente à de battery.capacity.
        else if (Stat("battery.health") is "fail")
        {
            Cap(3, $"estado da bateria: {Val("battery.health")} — abaixo do mínimo vendável");
            parts.Add("bateria");
        }
        else if (Stat("battery.health") is "warn")
        {
            Cap(2, $"estado da bateria: {Val("battery.health")}");
            parts.Add("bateria");
        }
        if (Stat("battery.cycles") is "warn")
            Cap(2, $"ciclos altos ({Val("battery.cycles")}) — degradação esperada");

        // ── sessão de potência: porta/cabo + resistência interna ─────────
        if (Stat("power.charge") is "warn" or "fail")
        {
            Cap(2, $"caminho de carga fraco ({Val("power.charge")})");
            parts.Add("porta de carga");
        }
        if (Stat("power.resistance") is "warn")
        {
            Cap(2, $"resistência interna alta ({Val("power.resistance")}) — célula envelhecida");
            parts.Add("bateria");
        }
        if (Stat("power.thermal") is "warn")
        {
            Cap(2, "célula aqueceu sob carga mais que o processador — bateria a trabalhar no limite");
            parts.Add("bateria");
        }
        if (Stat("usb.stability") is "warn")
        {
            Cap(2, $"ligação USB instável ({Val("usb.stability")}) — porta com folga ou pinos gastos");
            parts.Add("porta de carga");
        }
        // Perfil de desempenho (Fase C): as mesmas anomalias do SCAN+ mas
        // medidas numa janela de minutos — evidência mais forte, mesmo teto.
        // perf.workload/throttle/current/battery são medições de contexto,
        // não veredictos de defeito — ficam fora do grade de propósito.
        if (Stat("perf.thermal") is "warn")
        {
            Cap(2, "temperaturas extremas durante o perfil de stress — dissipação térmica a falhar");
            parts.Add("dissipação térmica");
        }
        if (Stat("perf.usb") is "warn")
        {
            Cap(2, $"ligação USB instável no perfil ({Val("perf.usb")}) — porta com folga ou pinos gastos");
            parts.Add("porta de carga");
        }

        // ── ecrã / toque ─────────────────────────────────────────────────
        if (Stat("test.touch") is "fail")
        {
            Cap(3, $"toque falhou ({Val("test.touch")}) — ecrã defeituoso");
            parts.Add("ecrã");
        }
        else if (Stat("test.touch") is "warn")
        {
            Cap(2, $"toque parcial ({Val("test.touch")})");
            parts.Add("ecrã");
        }
        if (Stat("test.screen") is "warn" or "fail")
        {
            Cap(Stat("test.screen") == "fail" ? 3 : 2, "ecrã com defeitos visuais");
            parts.Add("ecrã");
        }
        if (Stat("test.edges") is "warn" or "fail")
        {
            Cap(2, $"toque morto nas bordas ({Val("test.edges")}) — flat ou ecrã aftermarket");
            parts.Add("ecrã");
        }
        if (Stat("sensor.multitouch") is "warn")
        {
            Cap(2, $"multi-toque limitado ({Val("sensor.multitouch")}) — painel degradado");
            parts.Add("ecrã");
        }
        if (Stat("sensor.speaker") is "fail")
        {
            Cap(2, "altifalante sem som no teste do tom");
            parts.Add("altifalante");
        }
        if (Stat("sensor.earpiece") is "fail")
        {
            Cap(2, "auricular sem som no tom grave (320 Hz)");
            parts.Add("auricular");
        }
        // Só conta quando o microfone foi mesmo testado: em HTTP LAN o browser
        // não dá contexto seguro e o resultado fica "skipped", não "fail".
        if (Stat("sensor.mic") is "fail")
        {
            Cap(2, "microfone sem sinal na gravação de teste");
            parts.Add("microfone");
        }

        // ── checklist físico ─────────────────────────────────────────────
        var checklistDone = 0;
        foreach (var item in ChecklistItems)
        {
            var s = Stat(item.Key);
            if (s is null or "skipped") continue;
            checklistDone++;
            if (s is "warn" or "fail")
            {
                // Weight → teto: 0=cosmético→B(1) · 1=funcional→C(2) · 2=crítico→D(3).
                Cap(item.Weight + 1, $"{item.LabelPt} — defeito marcado pelo técnico");
                var part = PartFor(item.Key);
                if (part is not null) parts.Add(part);
            }
        }

        // ── restantes falhas funcionais ──────────────────────────────────
        if (Stat("sensor.vibrate") is "fail")
        {
            Cap(2, "motor de vibração não respondeu");
            parts.Add("motor de vibração");
        }
        if (Stat("logs.panics") is "fail" or "warn")
            Cap(2, $"kernel panics / falhas de sistema no histórico ({Val("logs.panics")}) — investigar placa");

        // ── piso comum da cobertura/anomalias ────────────────────────────
        // As regras específicas acima continuam a explicar os casos conhecidos;
        // este piso garante que qualquer aviso/falha ou teste em falta conta
        // da mesma maneira no ecrã, no relatório e no registo.
        if (functional.Letter is not "—")
        {
            var floor = "ABCD".IndexOf(functional.Letter);
            if (floor > ceiling)
            {
                ceiling = floor;
                reasons.Add(scanEntries.Any(e => e.Status == "fail")
                    ? "falhas funcionais encontradas"
                    : scanEntries.Any(e => e.Status == "warn")
                        ? "avisos funcionais encontrados"
                        : "testes por concluir — o grau pode melhorar ou piorar");
            }
        }

        // ── scan falhado: recolha incompleta — teto B, nunca A ───────────
        // Um scan que morreu a meio leu só parte do aparelho. E se nem um
        // check crítico foi lido, não há base para grau nenhum ("—" abaixo).
        // Leitura crítica exige um RESULTADO — a presença da chave não
        // chega: security.bootloader gravado como `skipped` (prop ausente
        // neste modelo) ou bateria `unavailable` não medem nada, e um scan
        // parcial só com isso não pode sair com grau B — fica sem grau.
        var criticalRead = CriticalChecks.Any(k =>
            r.Results.TryGetValue(k, out var critical)
            && critical.Status is not "skipped" and not "unavailable");
        var scanFailed = Stat("scan") is "fail" or "warn";
        if (scanFailed && criticalRead)
            Cap(1, "recolha incompleta — o grau reflete só o que foi lido");

        // ── montagem do veredicto ────────────────────────────────────────
        var grade = "ABCD"[ceiling].ToString();
        // A cobertura vem de FunctionalTests: meta-estado ("scan"), derivados
        // ("grade.*", "health.*", "suggest.*"), registo de atendimento e
        // medições de contexto não são testes; "skipped" fica no denominador
        // mas não conta como feito; "unavailable" não é testável neste aparelho.
        // Assim o denominador aqui é exatamente o que o ecrã mostra.
        var tested = assessment.TestedCount;
        if (scanFailed && !criticalRead)
        {
            grade = "—";
            reasons.Clear();
            reasons.Add("scan falhou antes de ler os checks críticos (bateria, IMEI, bootloader) — sem base para um grau");
        }
        else if (tested == 0)
        {
            grade = "—";
            reasons.Clear();
            reasons.Add("sem dados de scan — liga um telemóvel ou executa o SCAN primeiro");
        }
        else if (checklistDone == 0)
        {
            reasons.Add("checklist físico por preencher — o grau pode melhorar ou piorar");
        }

        var coverageText = tested == assessment.TotalTests
            ? $"{tested} testes feitos"
            : $"{tested} de {assessment.TotalTests} testes feitos";
        var verdict = reasons.Count == 0
            ? $"Grau {grade} — sem anomalias nos {assessment.TotalTests} testes."
            : $"Grau {grade} — {string.Join("; ", reasons.Distinct())}; {coverageText}.";

        return new GradeResult
        {
            Grade = grade,
            Reasons = reasons.Distinct().ToList(),
            Parts = parts.Distinct().ToList(),
            Verdict = verdict,
            TotalTests = assessment.TotalTests,
            TestedCount = assessment.TestedCount,
            PassedCount = assessment.PassedCount,
            Provisional = scanFailed || assessment.Provisional,
        };
    }

    /// <summary>Escreve o grau, veredicto e peças como checks do relatório — viajam no intake/IA.</summary>
    public static void ApplyTo(DeviceReport r, GradeResult g)
    {
        r.Set("grade.overall", g.Grade switch
        {
            "D" => "fail",
            "C" => "warn",
            // Sem grau não há veredicto — «pass» era lido como «Conforme»
            // no relatório da seguradora sem se ter medido nada.
            "—" => "skipped",
            _ => "pass",
        }, g.Grade, g.Verdict);
        if (g.Parts.Count > 0)
            r.Set("suggest.parts", "info", string.Join(", ", g.Parts),
                "peças prováveis a partir das falhas — confirma antes de orçamentar");
    }

    /// <summary>Atalho: recomputa e grava o grau no próprio relatório.</summary>
    public static GradeResult Apply(DeviceReport r)
    {
        var g = Compute(r);
        ApplyTo(r, g);
        return g;
    }

    private static string? PartFor(string checklistKey) => checklistKey switch
    {
        "checklist.charge_port" => "porta de carga",
        "checklist.screen_visual" => "ecrã",
        "checklist.backglass" => "tampa/vidro traseiro",
        "checklist.buttons" => "flex de botões",
        "checklist.speaker" => "altifalante",
        "checklist.earpiece" => "auricular",
        "checklist.biometrics" => "sensor biométrico",
        "checklist.cameras" => "câmara",
        "checklist.mic" => "microfone",
        _ => null,
    };

    private static string ReasonLabel(string key) => key switch
    {
        "security.mdm" => "gestão MDM ativa",
        "device.activation" => "bloqueio de ativação",
        _ => key,
    };

    private static int? ParsePct(string? v)
    {
        if (v is null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }
}
