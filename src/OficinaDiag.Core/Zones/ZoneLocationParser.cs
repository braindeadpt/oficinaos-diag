using System.Globalization;
using System.Text;

namespace OficinaDiag.Zones;

/// <summary>
/// Extrai posições simples («canto inferior direito», «upper left», …) do
/// texto de um resultado e converte-as em coordenadas normalizadas dentro da
/// zona física correspondente. Sem indicação de sítio não há coordenadas — o
/// PhoneMap fica no centro da zona, como antes.
/// </summary>
public static class ZoneLocationParser
{
    private readonly record struct Region(double Left, double Top, double Width, double Height);

    /// <summary>
    /// Devolve true quando o texto indica horizontal ou vertical. As frações
    /// dentro da região são conservadoras: o marcador aproxima-se do lado sem
    /// cair em cima da margem/curva da silhueta.
    /// </summary>
    public static bool TryParse(DeviceZone zone, string? text, out double x, out double y)
    {
        x = y = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = Normalize(text);

        var right = HasAny(t, "direit", "right", "derech", "droit");
        var left = HasAny(t, "esquerd", "left", "izquierd", "gauche");
        var bottom = HasAny(t, "inferior", "bottom", "lower", "embaixo", "parte de baixo",
            "abajo", "bas ", "basse");
        var top = HasAny(t, "superior", "top", "upper", "topo", "parte de cima",
            "arriba", "haut", "haute");

        // Termos contraditórios no mesmo texto não são uma posição fiável —
        // mesmo que a outra dimensão seja clara, não se escolhe metade de uma
        // indicação ambígua.
        if ((right && left) || (bottom && top)) return false;
        if (!right && !left && !bottom && !top) return false;

        var region = RegionFor(zone);
        // 18%/82% mantêm o marcador claramente deslocado mas dentro da zona —
        // nos cantos curvos do telemóvel, 95% já ficava por cima da moldura.
        var fx = right ? 0.82 : left ? 0.18 : 0.50;
        var fy = bottom ? 0.82 : top ? 0.18 : 0.50;
        x = region.Left + region.Width * fx;
        y = region.Top + region.Height * fy;
        return true;
    }

    private static Region RegionFor(DeviceZone zone) => zone switch
    {
        // Ecrã/traseira: quase toda a silhueta, com margem para a moldura curva.
        DeviceZone.Screen or DeviceZone.Back => new Region(0.07, 0.04, 0.86, 0.90),
        // Módulo traseiro das câmaras (x 24–101, y 24–140 no desenho 220×440).
        DeviceZone.Cameras => new Region(0.11, 0.055, 0.35, 0.263),
        // Botões vivem nas duas laterais; a horizontal manda mais que o centro.
        DeviceZone.Buttons => new Region(0.02, 0.20, 0.96, 0.18),
        DeviceZone.Port => new Region(0.42, 0.94, 0.16, 0.055),
        DeviceZone.Sim => new Region(0.005, 0.25, 0.07, 0.23),
        DeviceZone.Interior => new Region(0.25, 0.20, 0.50, 0.50),
        _ => new Region(0.20, 0.10, 0.60, 0.80),
    };

    private static bool HasAny(string text, params string[] needles) =>
        needles.Any(text.Contains);

    /// <summary>Minúsculas sem acentos — «inferior»/«inférieur» não dependem do teclado.</summary>
    private static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
