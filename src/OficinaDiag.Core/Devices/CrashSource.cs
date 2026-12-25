using System.Globalization;
using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>
/// A parte do telemóvel que mais falha, quando a maioria das falhas lidas é dela.
/// Só se nomeiam partes conhecidas do sistema: o resto pode ser uma aplicação do
/// cliente e não sai daqui.
/// </summary>
public sealed partial record CrashSource(string Id, int Count, int Read)
{
    private static readonly (string Id, string Text, string[] Processes)[] Known =
    [
        ("nfc", "NFC", ["com.android.nfc", "hardware.nfc"]),
        ("bluetooth", "Bluetooth", ["com.android.bluetooth", "hardware.bluetooth"]),
        ("wifi", "Wi-Fi", ["wificond", "wpa_supplicant", "hardware.wifi"]),
        ("camera", "câmara", ["cameraserver", "camera.provider"]),
        ("audio", "som", ["audioserver", "hardware.audio"]),
        ("phone", "rede móvel", ["com.android.phone", "/rild"]),
    ];

    /// <summary>Minutos desde a última falha, à hora do telemóvel. null quando não se leu.</summary>
    public int? MinutesSinceLast { get; init; }

    /// <summary>O NFC já estava desligado na leitura: não há mais nada para desligar.</summary>
    public bool Off { get; init; }

    /// <summary>O Android escreve «mState=off» e a Samsung «State: off». null quando não se percebe.</summary>
    public static bool? NfcOn(string? dump) =>
        NfcState().Match(dump ?? "") is { Success: true } m ? m.Groups[1].Value.Equals("on", StringComparison.OrdinalIgnoreCase) : null;

    /// <summary>«há 5 minutos», na língua da interface. null quando não se leu.</summary>
    public string? LastSeen => MinutesSinceLast switch
    {
        null => null,
        < 120 => L10n.F("crash.last.minutes", MinutesSinceLast),
        < 2880 => L10n.F("crash.last.hours", MinutesSinceLast / 60),
        _ => L10n.F("crash.last.days", MinutesSinceLast / 1440),
    };

    /// <summary>Duas linhas: a hora da última falha e a hora do telemóvel.</summary>
    public static int? MinutesBetween(string? output)
    {
        var times = (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return times.Length == 2 && Time(times[0]) is { } last && Time(times[1]) is { } now && now >= last
            ? (int)Math.Min((now - last).TotalMinutes, 5_256_000)
            : null;

        static DateTime? Time(string text) => DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
    }

    /// <summary>Nome na língua da interface.</summary>
    public string Name => L10n.T("crash.source." + Id);

    /// <summary>Texto guardado no detalhe de logs.crashes, lido de volta por <see cref="Parse"/>.</summary>
    public string Detail =>
        $"componente que mais falha: {Known.First(k => k.Id == Id).Text}, {Count} de {Read} falhas lidas"
        + (MinutesSinceLast is { } minutes ? $", última há {minutes} min" : "")
        + (Off ? ", desligado agora" : "");

    /// <summary>Linhas «  384 >>> com.android.nfc &lt;&lt;&lt;». null sem uma maioria clara.</summary>
    public static CrashSource? FromProcesses(string? output)
    {
        var read = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match line in ProcessLine().Matches(output ?? ""))
        {
            var count = int.Parse(line.Groups[1].Value, CultureInfo.InvariantCulture);
            read += count;
            var id = Known.FirstOrDefault(k => k.Processes.Any(p =>
                line.Groups[2].Value.Contains(p, StringComparison.Ordinal))).Id;
            if (id is not null) counts[id] = counts.GetValueOrDefault(id) + count;
        }
        if (counts.Count == 0) return null;
        var (top, most) = counts.MaxBy(c => c.Value);
        return most > 3 && most * 2 > read ? new CrashSource(top, most, read) : null;
    }

    public static CrashSource? Parse(string? detail)
    {
        var m = SavedText().Match(detail ?? "");
        if (!m.Success) return null;
        var id = Known.FirstOrDefault(k => k.Text == m.Groups[1].Value).Id;
        return id is null ? null : new CrashSource(id,
            int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture))
        {
            MinutesSinceLast = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : null,
            Off = m.Groups[5].Success,
        };
    }

    public static CrashSource? Of(CheckResult? crashes) =>
        crashes?.Status == "warn" ? Parse(crashes.Detail) : null;

    public static CrashSource? Of(DeviceReport report) =>
        Of(report.Results.TryGetValue("logs.crashes", out var crashes) ? crashes : null);

    /// <summary>Uma frase para o resumo e para o assistente. null sem componente conhecido.</summary>
    public static string? Summary(CheckResult? crashes) => Of(crashes) is not { } source ? null
        : DeviceValueText.SystemCrashes(crashes!.Value) is { } system
            ? L10n.F("crash.summary", source.Name, system)
            : L10n.F("area.headline.crashsource", source.Name);

    [GeneratedRegex(@"^\s*(\d{1,8}) >>> (\S+) <<<", RegexOptions.Multiline)]
    private static partial Regex ProcessLine();

    [GeneratedRegex(@"componente que mais falha: ([^,]+), (\d{1,8}) de (\d{1,8}) falhas lidas(?:, última há (\d{1,8}) min)?(, desligado agora)?")]
    private static partial Regex SavedText();

    [GeneratedRegex(@"^\s*(?:mState=|State:\s*)(on|off)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex NfcState();
}
