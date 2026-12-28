using System.Text.RegularExpressions;
using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

/// <summary>Legenda curta para distinguir aparelhos sem mostrar o identificador completo.</summary>
public static class DeviceCaption
{
    public static string ShortId(string? id)
    {
        var value = DeviceIds.Canonical(id)?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length <= 4) return string.Empty;
        if (value.StartsWith("emulator", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("adb-", StringComparison.OrdinalIgnoreCase)
            || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || value.Equals("unknown serial", StringComparison.OrdinalIgnoreCase)
            || value.Equals("null", StringComparison.OrdinalIgnoreCase)
            || value.Equals("none", StringComparison.OrdinalIgnoreCase)
            || value.Equals("n/a", StringComparison.OrdinalIgnoreCase)
            || value.Equals("serial", StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        // UDIDs modernos têm dois grupos hexadecimais separados por hífen.
        // Os restantes seriais aceites são estritamente alfanuméricos.
        if (!Regex.IsMatch(value, @"\A(?:[A-Za-z0-9]{5,64}|[0-9A-Fa-f]{8}-[0-9A-Fa-f]{16})\z"))
            return string.Empty;
        if (value.All(c => c == value[0])) return string.Empty;
        return "•• " + value[^4..];
    }

    public static string Label(string label, string? id)
    {
        var canonical = DeviceIds.Canonical(id)?.Trim();
        var shortId = ShortId(id);
        var name = label.Trim();
        if (!string.IsNullOrEmpty(canonical))
        {
            if (string.Equals(name.TrimEnd('!'), canonical, StringComparison.OrdinalIgnoreCase))
                name = string.Empty;
            else if (canonical.Length > 4)
                name = name.Replace(canonical + "!", shortId, StringComparison.OrdinalIgnoreCase)
                    .Replace(canonical, shortId, StringComparison.OrdinalIgnoreCase).Trim();
        }
        if (name.Length == 0) name = L10n.T("state.device.unknown");
        if (shortId.Length == 0 || name.Contains(shortId, StringComparison.OrdinalIgnoreCase)) return name;
        return name + " · " + shortId;
    }
}
