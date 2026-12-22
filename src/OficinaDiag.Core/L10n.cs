using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace OficinaDiag;

/// <summary>
/// UI strings PT/EN/ES/FR, mais o pseudo-locale xx usado nas capturas.
/// Os textos de cada língua vivem em <c>Localization/{pt,en,es,fr}.json</c>
/// embutidos no assembly do Core e carregados uma vez em memória.
/// Report-detail strings produced by the collectors stay PT — they land in
/// the HTML/PDF reports sent to the (PT-market) shop.
/// </summary>
public static class L10n
{
    public static string Current { get; private set; } = "pt";

    /// <summary>Fired when the language changes — open windows re-apply strings.</summary>
    public static event Action? Changed;

    /// <summary>Idiomas visíveis ao utilizador. xx é só pseudo-locale de captura/teste.</summary>
    public static readonly string[] Languages = ["pt", "en", "es", "fr"];

    /// <summary>OS language → default app language (pt for unsupported languages).</summary>
    public static string AutoDetect() =>
        Languages.Contains(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
            ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            : "pt";

    public static void Set(string code)
    {
        code = code is "en" or "es" or "fr" or "xx" ? code : "pt";
        if (code == Current) return;
        Current = code;
        Changed?.Invoke();
    }

    public static string T(string key)
    {
        if (Current == "xx")
            return Pseudo(D["pt"].TryGetValue(key, out var pt) ? pt : key);
        return D[Current].TryGetValue(key, out var s) ? s
            : D["pt"].TryGetValue(key, out s) ? s
            : key;
    }

    /// <summary>
    /// Pseudo-locale de captura: preserva placeholders, marca os limites da
    /// string e estica o texto cerca de 35% para denunciar clipping/truncamento.
    /// </summary>
    internal static string Pseudo(string source)
    {
        if (string.IsNullOrEmpty(source)) return source;
        var extra = (int)Math.Ceiling(source.Length * 0.35);
        return "⟦" + source
            .Replace("a", "á").Replace("e", "é").Replace("i", "í")
            .Replace("o", "ó").Replace("u", "ú")
            .Replace("A", "Á").Replace("E", "É").Replace("I", "Í")
            .Replace("O", "Ó").Replace("U", "Ú")
            + new string('x', extra) + "⟧";
    }

    /// <summary>Validação de manifestos: a chave tem de existir nos dois idiomas estáveis.</summary>
    internal static bool HasKeyInPtAndEn(string key) =>
        D["pt"].ContainsKey(key) && D["en"].ContainsKey(key);

    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(key), args);

    /// <summary>Button caption — sem decoração: o desenho vem do estilo do tema.</summary>
    public static string Btn(string key) => T(key);

    /// <summary>Section header — sem prefixos ASCII: a hierarquia é visual.</summary>
    public static string Section(string key) => T(key);

    private static readonly Dictionary<string, Dictionary<string, string>> D = LoadAll();

    private static Dictionary<string, Dictionary<string, string>> LoadAll()
    {
        var assembly = typeof(L10n).Assembly;
        var all = new Dictionary<string, Dictionary<string, string>>(Languages.Length, StringComparer.Ordinal);
        foreach (var lang in Languages)
        {
            var resourceName = $"OficinaDiag.Localization.{lang}.json";
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException("recurso de tradução em falta: " + resourceName);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                ?? throw new InvalidOperationException("recurso de tradução vazio ou inválido: " + resourceName);
            all[lang] = dict;
        }
        return all;
    }
}
