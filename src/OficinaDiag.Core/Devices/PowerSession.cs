namespace OficinaDiag.Devices;

/// <summary>Uma amostra da sessão de potência [SCAN+]/[PERFIL]. Phase: 1=base, 2=carga de trabalho/stress, 3=recuperação.</summary>
public sealed record PowerSample(double T, int Phase, int? Milliamps, double? Volts,
    double? TempC, int? Percent, bool? Charging, double? NegotiatedWatts,
    double? SocTempC = null, double? CpuFreqMhz = null);

/// <summary>
/// Contador de quedas USB do host durante uma sessão SCAN+ — vive no
/// MainWindow mas a contagem/reposição é testável aqui. Duas regras:
/// - A contagem é POR TENTATIVA e POR JANELA DE MEDIÇÃO: cada Begin
///   repõe o contador e End desarma-o. Quedas da tentativa anterior ou
///   depois do fim das medições (o técnico a desligar o cabo para
///   gravar) não são do teste — o relatório mede estabilidade DURANTE
///   os ~60 s de sessão.
/// </summary>
public sealed class UsbDropCounter
{
    private readonly string _deviceId;
    private bool _armed;

    public UsbDropCounter(string deviceId) => _deviceId = deviceId;

    /// <summary>Quedas vistas pelo host desde o último Begin.</summary>
    public int Count { get; private set; }

    /// <summary>Abre a janela de medição — repõe a contagem e arma o contador.</summary>
    public void Begin()
    {
        Count = 0;
        _armed = true;
    }

    /// <summary>Fim das medições — quedas depois disto já não pertencem ao teste.</summary>
    public void End() => _armed = false;

    /// <summary>Evento do detector — só conta quedas DO aparelho, e só armado.</summary>
    public void OnDeviceDetached(string detachedId)
    {
        if (_armed && detachedId == _deviceId) Count++;
    }
}

/// <summary>Resultado analisado da sessão — transforma-se em checks do relatório.</summary>
public sealed class PowerSessionResult
{
    public required string ChargeStatus { get; init; }
    public required string ChargeValue { get; init; }
    public required string ChargeDetail { get; init; }
    public double? RealWatts { get; init; }
    public int? InternalResistanceMohm { get; init; }
    public int? VoltageSagMv { get; init; }
    public double? MaxTempC { get; init; }
    /// <summary>ΔT da célula e do SoC durante a carga — quem aquece diz onde está o defeito.</summary>
    public double? BatteryRiseC { get; init; }
    public double? SocRiseC { get; init; }
    /// <summary>Desconexões USB vistas pelo host durante a sessão — porta/cabo instável.</summary>
    public int UsbDrops { get; set; }
    public int SampleCount { get; init; }
    public int DurationSec { get; init; }

    /// <summary>Escreve os checks da sessão no relatório — viajam no intake/IA como os outros.</summary>
    public void ApplyTo(DeviceReport r)
    {
        r.Set("power.charge", ChargeStatus, ChargeValue, ChargeDetail);
        if (InternalResistanceMohm is { } ir)
            r.Set("power.resistance", ir > 400 ? "warn" : "info", $"{ir} mΩ",
                ir > 400
                    ? "célula envelhecida — previsível desligar antes dos 10–15%"
                    : "ΔV/ΔI sob carga de ecrã — dentro do saudável");
        if (VoltageSagMv is { } sag && InternalResistanceMohm is null)
            r.Set("power.resistance", sag > 150 ? "warn" : "info", $"{sag} mV de queda",
                "sag de tensão sob carga — resistência interna indeterminada neste driver");
        if (MaxTempC is { } t)
            r.Set("power.temp", t > 42 ? "warn" : "info", $"{t:0.#} °C",
                t > 42 ? "aqueceu durante o teste" : null);
        if (BatteryRiseC is { } br && SocRiseC is { } sr)
        {
            // Cruz célula vs SoC: quem aqueceu diz se o calor vem da bateria
            // ou do processador — distingue defeito de peça de throttling.
            var v = $"célula {br:+0.#;-0.#;0} °C, SoC {sr:+0.#;-0.#;0} °C";
            if (br - sr >= 3)
                r.Set("power.thermal", "warn", v,
                    "a célula aqueceu mais que o processador — a bateria está a trabalhar, não é só o ecrã");
            else if (sr - br >= 3)
                r.Set("power.thermal", "info", v,
                    "o calor veio do processador — dissipação normal sob carga, não é defeito da bateria");
            else
                r.Set("power.thermal", "info", v, "aquecimento equilibrado entre célula e SoC");
        }
        if (UsbDrops > 0)
            r.Set("usb.stability", "warn", $"{UsbDrops} desconexão(ões)",
                "o host viu o USB cair durante a sessão — porta com folga, pinos gastos ou cabo do cliente fraco");
        else if (SampleCount == 0)
            // Sessão sem amostras não observou nada — «ligação estável»
            // seria uma verificação fabricada que ainda infla a coverage.
            r.Set("usb.stability", "skipped", "sem observação",
                "sessão sem amostras — estabilidade USB não observada");
        else
            r.Set("usb.stability", "pass", "ligação estável",
                "sem desconexões durante ~60 s de teste contínuo");
        // Meta da sessão: com zero amostras é skipped — como "info"
        // contava para a coverage do Grader e uma bancada vazia ganhava
        // grau A sem ter medido seja o que for.
        r.Set("power.session", SampleCount == 0 ? "skipped" : "info",
            $"{SampleCount} amostras, {DurationSec}s",
            SampleCount == 0
                ? "bancada inconclusiva — repete a sessão"
                : "sessão SCAN+ — base, carga de ecrã e recuperação");
    }
}

public static class PowerAnalyzer
{
    private const string ChargeFullDetail =
        "bateria cheia ou no limite de carga definido no telemóvel, a porta não foi medida. Repete com menos de 75 %";

    /// <summary>
    /// Corrente líquida com sinal: + a carregar, − a descarregar.
    /// Drivers Android sem sinal ficam positivos — o IR pode ficar indeterminado.
    /// </summary>
    private static double? NetMa(PowerSample s) => s.Milliamps is { } m
        ? s.Charging == false ? -m : m
        : null;

    /// <summary>Analisa: fase 1 = base (cabo PC, ~2.5W), fase 2 = ecrã+câmara ligada, fase 3 = recuperação.</summary>
    public static PowerSessionResult Analyze(List<PowerSample> samples)
    {
        var baseSamples = samples.Where(s => s.Phase == 1).ToList();
        var load = samples.Where(s => s.Phase == 2).ToList();
        var maxTemp = samples.Where(s => s.TempC is { }).Select(s => s.TempC!.Value)
            .DefaultIfEmpty().Max();
        var dur = (int)(samples.LastOrDefault()?.T ?? 0);

        // Carga via porta do PC — honestamente é só isso que o cabo de dados permite medir
        var charging = samples.Where(s => s.Phase != 2 && s.Milliamps is > 30 && s.Charging != false).ToList();
        // Telemetria de corrente: se NENHUMA amostra das fases de carga
        // (fora da fase de esforço, como no filtro `charging`) trouxe mA,
        // o driver não expõe corrente — a lista vazia é falta de medição,
        // não prova de porta morta. skipped fica neutro no health score.
        var currentExposed = samples.Any(s => s.Phase != 2 && s.Milliamps is not null);
        // Com a bateria cheia, ou parada no limite de carga que o dono
        // escolheu (80 % ou 85 %), o telemóvel deixa de puxar corrente e uma
        // porta boa parecia avariada. No limite de carga só conta se também não
        // estiver a gastar: com consumo a sério, a carga não está a entrar.
        var idle = samples.Where(s => s.Phase != 2).ToList();
        var minPercent = idle.Min(s => s.Percent);
        var chargeFull = minPercent >= 95;
        var chargeHeld = minPercent >= 78 && idle.All(s => s.Milliamps is null or <= 30);
        double? realW = null;
        var withW = charging.Where(s => s.Volts is { }).ToList();
        if (withW.Count > 2)
            realW = withW.Average(s => s.Volts!.Value * s.Milliamps!.Value / 1000.0);
        var avgMa = charging.Count > 0 ? charging.Average(s => s.Milliamps ?? 0) : 0;

        // Resistência interna: ΔV/ΔI na transição base→carga de trabalho.
        // Sob carga o telemóvel puxa mais da bateria → tensão afunda I·R.
        int? irMohm = null;
        int? sagMv = null;
        var baseTail = baseSamples.Where(s => s.Volts is { } && s.Milliamps is { }).TakeLast(5).ToList();
        var loadHead = load.Skip(1).Where(s => s.Volts is { } && s.Milliamps is { }).Take(5).ToList();
        if (baseTail.Count >= 3 && loadHead.Count >= 2)
        {
            var vBase = baseTail.Average(s => s.Volts!.Value);
            var vLoad = loadHead.Average(s => s.Volts!.Value);
            var iBase = baseTail.Select(s => NetMa(s) ?? 0).Average();
            var iLoad = loadHead.Select(s => NetMa(s) ?? 0).Average();
            sagMv = (int)((vBase - vLoad) * 1000);
            var dI = (iBase - iLoad) / 1000.0; // A — positivo quando a bateria passa a dar mais
            var ir = vBase - vLoad;            // V — sag positivo
            if (dI > 0.15 && ir > 0.010)
            {
                var mohm = ir / dI * 1000;
                if (mohm is > 20 and < 2000) irMohm = (int)mohm;
            }
        }

        // Subida térmica por zona — média da base vs. pico em carga/recuperação.
        double? Rise(Func<PowerSample, double?> sel)
        {
            var b = baseSamples.Select(sel).Where(v => v is { }).Select(v => v!.Value).ToList();
            var hot = samples.Where(s => s.Phase != 1).Select(sel)
                .Where(v => v is { }).Select(v => v!.Value).ToList();
            if (b.Count == 0 || hot.Count == 0) return null;
            return hot.Max() - b.Average();
        }
        var battRise = Rise(s => s.TempC);
        var socRise = Rise(s => s.SocTempC);

        // Veredicto do caminho de carga (porta USB do PC — 2.5W é o normal)
        string status, detail;
        if (charging.Count == 0)
        {
            if (!currentExposed)
            {
                status = "skipped";
                detail = "corrente não exposta pelo driver — caminho de carga não medido (não é defeito do aparelho)";
            }
            else if (chargeFull || chargeHeld)
            {
                status = "skipped";
                detail = ChargeFullDetail;
            }
            else
            {
                status = "warn";
                detail = "não entra carga pela porta — cabo sem dados+power, porta suja ou circuito de carga morto";
            }
        }
        else if (chargeFull && (realW ?? 0) < 0.8)
        {
            status = "skipped";
            detail = ChargeFullDetail;
        }
        else if (realW is { } rw)
        {
            status = rw < 0.8 ? "warn" : "info";
            detail = rw < 0.8
                ? $"só {rw:0.#} W nem pela porta do PC — suspeita de porta/cabo"
                : $"{rw:0.#} W via porta USB do PC — caminho de carga íntegro (carregador de parede não medido)";
        }
        else
        {
            status = "info";
            detail = $"aceita carga (~{avgMa:0} mA) via porta do PC";
        }

        return new PowerSessionResult
        {
            ChargeStatus = status,
            // skipped não tem valor medido — "0 mA" sugeria leitura real.
            ChargeValue = status == "skipped" ? "—"
                : realW is { } rw2 ? $"{rw2:0.#} W" : $"{avgMa:0} mA",
            ChargeDetail = detail,
            RealWatts = realW,
            InternalResistanceMohm = irMohm,
            VoltageSagMv = sagMv,
            MaxTempC = maxTemp > 0 ? maxTemp : null,
            BatteryRiseC = battRise,
            SocRiseC = socRise,
            SampleCount = samples.Count,
            DurationSec = dur,
        };
    }
}
