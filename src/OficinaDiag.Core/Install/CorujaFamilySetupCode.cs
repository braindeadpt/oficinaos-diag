using System.Text.RegularExpressions;

namespace OficinaDiag.Install;

/// <summary>Os três valores que a ligação à nuvem da família precisa.</summary>
internal sealed record CorujaFamilySetup(string CloudUrl, string CloudKey, string ElderId);

/// <summary>
/// Código de ligação da Coruja Família. Formato canónico proposto para o QR
/// e para copiar/colar:
/// <c>coruja-family://setup?v=1&amp;url=…&amp;key=…&amp;elder=…</c>.
/// O payload é só configuração — não é uma credencial nova e nunca substitui
/// o código de vinculação gerado pelo telemóvel para as ordens remotas.
/// </summary>
internal static class CorujaFamilySetupCode
{
    private static readonly Regex ElderPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.Compiled);
    public const string Scheme = "coruja-family";
    public const string Host = "setup";

    public static string Build(string cloudUrl, string cloudKey, string elderId) =>
        Scheme + "://setup?v=1"
        + "&url=" + Uri.EscapeDataString(cloudUrl)
        + "&key=" + Uri.EscapeDataString(cloudKey)
        + "&elder=" + Uri.EscapeDataString(elderId);

    public static bool TryParse(string? text, out CorujaFamilySetup? setup)
    {
        setup = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) return false;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Scheme
            || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
            return false;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0) return false;
            var name = Uri.UnescapeDataString(part[..equals]);
            var value = Uri.UnescapeDataString(part[(equals + 1)..].Replace("+", "%20", StringComparison.Ordinal));
            if (!values.TryAdd(name, value)) return false;
        }

        if (values.TryGetValue("v", out var version) && version != "1") return false;
        if (!values.TryGetValue("url", out var url) || !IsValidCloudUrl(url)) return false;
        if (!values.TryGetValue("key", out var key) || !IsValidKey(key)) return false;
        if (!values.TryGetValue("elder", out var elder) || !ElderPattern.IsMatch(elder)) return false;

        setup = new CorujaFamilySetup(url, key, elder);
        return true;
    }

    private static bool IsValidCloudUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        return uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host is "127.0.0.1" or "::1" or "[::1]");
    }

    private static bool IsValidKey(string value) =>
        value.Length is >= 20 and <= 512 && value.All(c => !char.IsWhiteSpace(c));
}
