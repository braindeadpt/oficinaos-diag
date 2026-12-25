using System.Globalization;
using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>
/// Parses puros das saídas de adb, separados do I/O para poderem ser testados
/// sob qualquer cultura: em Windows pt-PT um <c>double.TryParse("38.5")</c>
/// sem InvariantCulture devolve 385 (o ponto é separador de milhares).
/// </summary>
public static class AdbParsing
{
    /// <summary>Tipos de conta cujo reset dispara FRP.</summary>
    private const string AccountTypes =
        @"com\.google|com\.samsung|com\.huawei|com\.xiaomi|com\.oppo";

    /// <summary>
    /// Conta contas de fabricante/Google uma única vez. O dump repete
    /// <c>type=com.google</c> em cada secção de sync/cache, por isso contar
    /// ocorrências da substring inflacionava o número (14 para 1 conta real).
    /// </summary>
    public static int? ParseAccountCount(string? dump)
    {
        if (dump is null) return null;
        var matches = Regex.Matches(dump,
            @"Account\s*\{\s*name=([^,}]+),\s*type=(" + AccountTypes + @")\b");
        if (matches.Count > 0)
            return matches
                .Select(m => $"{m.Groups[1].Value.Trim()}|{m.Groups[2].Value}".ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .Count();
        // Um dump com secções `Account {` que não bateram com o formato é um
        // «não sei», não um «não tem»: devolver 0 aqui virava «sem contas —
        // FRP não dispara» num telefone que pode estar preso a uma conta.
        if (dump.Contains("Account {", StringComparison.Ordinal)) return null;
        // Sem secções, o zero só é prova quando a linha sumário existe e diz
        // zero — o formato AOSP. Nos Samsung o `dumpsys account` mostra só
        // histórico e serviços registados: sem secções E sem linha, o comando
        // nada diz sobre contas vivas e o zero seria inventado. A linha com
        // N>0 sem secções legíveis também é um «não sei» — há contas mas
        // não se lhes vê o tipo.
        var sumario = Regex.Match(dump, @"^\s*Accounts:\s*(\d+)\s*$", RegexOptions.Multiline);
        if (!sumario.Success) return null;
        return TryInt(sumario.Groups[1].Value, out var n) && n == 0 ? 0 : null;
    }

    /// <summary>Linhas da lista de sensores. O primeiro sai sem «0x» quando o identificador é zero.</summary>
    public static int CountSensors(string? dump) => dump?.Split('\n')
        .Count(l => Regex.IsMatch(l, @"^\s*(?:0x[0-9a-f]+\)|[0-9a-f]+\)\s.+\|)")) ?? 0;

    /// <summary>«número do tipo + nome do fabricante» de cada sensor, separados por «; ».</summary>
    public static string SensorList(string? dump) => string.Join("; ",
        Regex.Matches(dump ?? "", @"^\s*(?:0x)?[0-9a-f]+\)\s*([^|\r\n]+?)\s*\|[^\r\n]*?\|\s*type:[^|\r\n]*\((\d+)\)", RegexOptions.Multiline)
            .Select(m => $"{m.Groups[2].Value} {m.Groups[1].Value.Replace(';', ' ')}"));

    /// <summary>
    /// Existe device/profile owner real? `Device Owner Type: -1` é o dump de
    /// um Android SEM gestão — procurar a substring "Device Owner" dava falso
    /// positivo (e, por estar nos HardLocks, capava o grau em D).
    /// </summary>
    /// <summary>
    /// Samsung: `mSavedBatteryUsage` são os ciclos de carga em centésimos
    /// (A10 real: 83718, com o kernel a dizer 837).
    /// </summary>
    public static int? ParseSavedCycles(string? dumpsysBattery) =>
        Regex.Match(dumpsysBattery ?? "", @"mSavedBatteryUsage:\s*(\d{3,6})\b") is { Success: true } m
            ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100 : null;

    /// <summary>
    /// Samsung OneUI: `mSavedBatteryAsoc` é a Absolute State of Charge que o
    /// fuel gauge calcula — a saúde real da célula quando o kernel não expõe
    /// `charge_full` no sysfs. 0–100; fora disso é lixo de dumpsys.
    /// </summary>
    public static int? ParseSavedAsoc(string? dumpsysBattery)
    {
        if (string.IsNullOrWhiteSpace(dumpsysBattery)) return null;
        var m = Regex.Match(dumpsysBattery, @"mSavedBatteryAsoc:\s*(\d+)");
        if (!m.Success) return null;
        return int.TryParse(m.Groups[1].Value, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var v) && v is > 0 and <= 100 ? v : null;
    }

    /// <summary>
    /// `null` = o texto não é uma resposta do serviço de políticas (vazio,
    /// acesso recusado): não prova que o aparelho não tem gestão.
    /// </summary>
    public static bool? HasDeviceOwner(string? dump)
    {
        if (string.IsNullOrWhiteSpace(dump)) return null;
        var type = Regex.Match(dump, @"Device Owner Type:\s*(-?\d+)");
        if (type.Success && TryInt(type.Groups[1].Value, out var t) && t > -1) return true;
        // Telemóvel de empresa com perfil pessoal (Android 11 ou superior): não
        // tem device owner, a empresa é dona através do perfil de trabalho.
        if (dump.Contains("isOrganizationOwnedDevice=true", StringComparison.Ordinal)) return true;
        // Dumps antigos não têm "Type": aceita só uma linha com componente real.
        if (Regex.IsMatch(dump, @"Device Owner:\s*\S+/\S+")) return true;
        return type.Success || dump.Contains("Device Policy Manager state", StringComparison.OrdinalIgnoreCase)
            ? false : null;
    }

    /// <summary>Perfil gerido: trabalho num telemóvel pessoal ou supervisão parental.</summary>
    public static bool HasProfileOwner(string? dump) =>
        Regex.IsMatch(dump ?? "", @"^\s*Profile Owner \(User \d+\):", RegexOptions.Multiline);

    /// <summary>
    /// Campo numérico do `dumpsys battery`, só no início da linha: procurar
    /// «voltage:» no meio do texto apanhava «Max charging voltage: 5000000»,
    /// que vem antes e é do carregador, e dava 5000 V à bateria.
    /// </summary>
    public static string? BatteryField(string? dump, string field)
    {
        var m = Regex.Match(dump ?? "", $@"^[ \t]*{Regex.Escape(field)}: (\d+)", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>`present: false` = equipamento sem bateria acessível (bancada).</summary>
    public static bool? ParsePresent(string? dump)
    {
        var m = Regex.Match(dump ?? "", @"present:\s*(true|false)");
        return m.Success ? m.Groups[1].Value == "true" : null;
    }

    /// <summary>Fonte de carga: «AC», «USB», «Wireless» ou «Dock». null sem nenhuma ligada.</summary>
    public static string? PowerSource(string? dump)
    {
        var m = Regex.Match(dump ?? "", @"^\s*(AC|USB|Wireless|Dock) powered: true", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Capacidade em mAh que o Android aprendeu nas cargas completas. A linha
    /// «Estimated battery capacity» fica de fora: é o valor de fábrica.
    /// </summary>
    public static double? ParseLearnedCapacity(string? dump)
    {
        double? Line(string which)
        {
            var m = Regex.Match(dump ?? "", which + @" learned battery capacity:\s*([\d.,]+)");
            return m.Success && TryDouble(m.Groups[1].Value.Replace(",", ""), out var mah) && mah > 0 ? mah : null;
        }
        // Mínimo igual ao máximo é um valor que nunca mudou: num A10 real com
        // anos de uso é o de fábrica, repetido pelo kernel. Não houve medição.
        var max = Line("Max");
        if (max is not null && Line("Min") == max) return null;
        // Há versões do Android que só escrevem o mínimo e o máximo.
        return Line("Last") ?? max;
    }

    /// <summary>Acima de 20 A só pode ser microamperes: nenhum telemóvel lá chega.</summary>
    public static bool IsMicroamps(string? raw) =>
        TryLong(raw?.Trim(), out var cur) && Math.Abs(cur) > 20_000;

    /// <summary>Corrente em mA + direção. O `status` do kernel ganha ao sinal.</summary>
    public static (int? Milliamps, bool? Charging) ParseProbeCurrent(string? raw, string? status,
        bool microamps = false)
    {
        if (!TryLong(raw, out var cur)) return (null, null);
        // drivers variam: µA ou mA
        var norm = microamps || IsMicroamps(raw) ? cur / 1000 : cur;
        var mA = (int)Math.Abs(norm);

        // Samsung/Exynos, MediaTek e Huawei invertem o sinal: negativo é a
        // carregar. O status é a fonte de verdade; o sinal só desempata.
        var st = status?.Trim().ToLowerInvariant();
        bool? charging = st switch
        {
            "charging" or "full" => true,
            "discharging" or "not charging" => false,
            _ => null,
        };
        charging ??= cur < 0 ? false : cur > 0 ? true : null;
        return (mA, charging);
    }

    /// <summary>
    /// Saída de `for f in current_now voltage_now temp status capacity`.
    /// Devolve null nos campos com placeholder `_` ou ilegíveis.
    /// </summary>
    public static (int? Milliamps, bool? Charging, double? Volts, double? TempC, int? Percent)
        ParseBatteryProbe(string? output, bool microamps = false)
    {
        var l = (output ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .ToArray();

        string? At(int i) => i < l.Length && l[i] != "_" ? l[i] : null;

        var (mA, charging) = ParseProbeCurrent(At(0), At(3), microamps);

        double? volts = null;
        if (TryDouble(At(1), out var uv))
            volts = uv > 100_000 ? uv / 1_000_000 : uv / 1000; // µV ou mV

        double? tempC = null;
        if (TryDouble(At(2), out var tp) && tp != 0)
            // O kernel dá décimos de °C (148 é 14,8), mas há marcas que dão graus
            // inteiros. Acima de 70 só podem ser décimos: o telemóvel já se tinha desligado.
            tempC = tp > 70 ? tp / 10 : tp;

        int? pct = TryInt(At(4), out var cp) ? cp : null;
        return (mA, charging, volts, tempC, pct);
    }

    /// <summary>
    /// Zonas térmicas: descarta leituras implausíveis (kernels Qualcomm
    /// reportam zonas dummy a 125000 ou -273000 m°C) e devolve a mais quente
    /// entre as que parecem ser de SoC/CPU.
    /// </summary>
    public static double? ParseSocTemp(string? output)
    {
        double? soc = null;
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(':');
            if (parts.Length != 2) continue;
            var type = parts[0].Trim().ToLowerInvariant();
            if (!TryDouble(parts[1].Trim(), out var raw)) continue;
            // Na Qualcomm, «soc» é a percentagem de carga da bateria (state of
            // charge), não a temperatura do processador, que vem em miligraus.
            if (type is "soc" or "socd" && raw is >= 0 and <= 100) continue;
            var c = raw > 500 ? raw / 1000 : raw; // miligraus → °C
            if (c is < -10 or > 115) continue;     // zona dummy / sensor avariado
            var isSoc = type.Contains("cpu") || type.Contains("soc") || type.Contains("ap")
                || type.Contains("kryo") || type.Contains("big") || type.Contains("little")
                || type.Contains("silver") || type.Contains("gold");
            if (isSoc && (soc is null || c > soc)) soc = c;
        }
        return soc;
    }

    /// <summary>
    /// Frequência de CPU: `scaling_cur_freq` vem em kHz por núcleo — faz-se a
    /// média dos valores plausíveis (100 MHz–4 GHz). Kernels que exigem root
    /// ou OEMs que escondem o nó devolvem lista vazia → null, nunca 0 MHz
    /// (0 ler-se-ia como «CPU parada»).
    /// </summary>
    public static double? ParseCpuFreqMhz(string? output)
    {
        var vals = new List<double>();
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryDouble(line.Trim(), out var khz)) continue;
            if (khz is < 100_000 or > 4_000_000) continue; // kHz — fora = lixo
            vals.Add(khz / 1000.0);
        }
        return vals.Count == 0 ? null : vals.Average();
    }

    /// <summary>Capacidade: kernels reportam µAh ou mAh — normaliza para mAh.</summary>
    public static double NormalizeMah(double value) => value > 100_000 ? value / 1000.0 : value;

    public static bool TryInt(string? s, out int v) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

    public static bool TryLong(string? s, out long v) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

    public static bool TryDouble(string? s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
}
