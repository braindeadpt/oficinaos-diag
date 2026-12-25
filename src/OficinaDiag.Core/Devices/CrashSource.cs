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

    /// <summary>Nome na língua da interface.</summary>
    public string Name => L10n.T("crash.source." + Id);

    /// <summary>Texto guardado no detalhe de logs.crashes, lido de volta por <see cref="Parse"/>.</summary>
    public string Detail =>
        $"componente que mais falha: {Known.First(k => k.Id == Id).Text}, {Count} de {Read} falhas lidas";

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
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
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

    [GeneratedRegex(@"componente que mais falha: ([^,]+), (\d{1,8}) de (\d{1,8}) falhas lidas")]
    private static partial Regex SavedText();
}
