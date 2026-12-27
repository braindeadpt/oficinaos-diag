using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// DG-UX1: uma chave só em PT apareceria em português a quem trabalha noutra
/// língua; um x:Key só num tema deixa um DynamicResource por resolver. Ambos
/// os erros passam a quebrar aqui, tal como hex fora dos dicionários de tema.
/// </summary>
[Collection(SerialCollection.Name)] // muda a língua do programa inteiro
public sealed class L10nAndThemesTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)\}", RegexOptions.Compiled);
    private static readonly Regex HexColor = new("#[0-9A-Fa-f]{3}(?:[0-9A-Fa-f]{3})?(?:[0-9A-Fa-f]{2})?\\b", RegexOptions.Compiled);
    private static readonly Regex UppercaseWord = new(@"[^\W\d_]{2,}", RegexOptions.Compiled);
    private static readonly Regex ResourceReference = new(@"\{(?:DynamicResource|StaticResource) ([^},]+)", RegexOptions.Compiled);
    private static readonly Regex XamlKey = new("x:Key=\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex TerminalSlashChrome = new(@"(?<![:/])//", RegexOptions.Compiled);
    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal)
    {
        "APAV", "ADB", "AI", "ANR", "ANRs", "API", "APK", "CPU", "CTT", "DFU", "EDL", "GB", "GDPR", "GPS", "GPU",
        "HTML", "HTTPS", "HTTP", "IA", "IMEI", "IMSI", "IP", "IVA", "JSON", "LAN", "LCD", "LLM",
        "MAC", "MB", "MDM", "MMS", "NFC", "NIF", "OEM", "OLED", "OS", "OTP", "PC", "PDF", "QR", "RAM",
        "OD", "RGPD", "ROM", "SIM", "SMS", "SoC", "SSD", "SSL", "TCP", "TLS", "TV", "UI", "URL", "USB", "VAT",
    };

    private static Dictionary<string, Dictionary<string, string>> Dicts()
    {
        var field = typeof(L10n).GetField("D", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        return (Dictionary<string, Dictionary<string, string>>)field!.GetValue(null)!;
    }

    [Fact]
    public void PtEnEsFrTemExatamenteAsMesmasChaves()
    {
        var d = Dicts();
        var pt = d["pt"].Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var lang in new[] { "en", "es", "fr" })
        {
            var keys = d[lang].Keys.ToHashSet(StringComparer.Ordinal);
            Assert.Empty(pt.Except(keys).Select(k => $"falta em {lang}: {k}"));
            Assert.Empty(keys.Except(pt).Select(k => $"extra em {lang}: {k}"));
        }
    }

    [Fact]
    public void PlaceholdersSaoOsMesmosENaoPartemOFormat()
    {
        var d = Dicts();
        foreach (var (key, pt) in d["pt"])
        {
            var ptIdx = Placeholder.Matches(pt).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToList();
            foreach (var lang in new[] { "en", "es", "fr" })
            {
                var text = d[lang][key];
                var idx = Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToList();
                Assert.True(ptIdx.SequenceEqual(idx), $"{lang}:{key}: {string.Join(',', idx)} != {string.Join(',', ptIdx)}");
                if (ptIdx.Count == 0) continue;

                // Argumentos dummy cobrem o índice máximo: um {2} sem {1} rebentava
                // em runtime com FormatException.
                var args = Enumerable.Range(0, ptIdx.Max() + 1).Select(i => (object?)$"v{i}").ToArray();
                Assert.NotNull(string.Format(CultureInfo.InvariantCulture, text, args));
            }
        }
    }

    [Fact]
    public void CopyNaoUsaCapsLockNemPontosMediosComoSeparadores()
    {
        foreach (var (lang, dict) in Dicts())
        foreach (var (key, value) in dict)
        {
            Assert.DoesNotContain('·', value);
            Assert.False(value.StartsWith("> ", StringComparison.Ordinal), $"{lang}:{key} começa com prompt ASCII");
            Assert.False(value.Contains("Oficina-OS", StringComparison.OrdinalIgnoreCase), $"{lang}:{key} usa o branding antigo");
            Assert.DoesNotMatch(TerminalSlashChrome, value);
            var caps = UppercaseWord.Matches(value)
                .Select(m => m.Value)
                // Comando SMS literal da Coruja, idêntico em todos os idiomas.
                .Where(w => !(key == "install.family.offline" && w == "ONDE"))
                .Where(w => w.Length >= 2 && w.ToUpperInvariant() == w)
                .Where(w => !Acronyms.Contains(w) && w != new string(w[0], w.Length))
                .ToList();
            Assert.Empty(caps.Select(w => $"{lang}:{key}:{w}"));
        }
    }

    [Fact]
    public void CopyGeradaPeloCoreNaoUsaPontosMediosComoSeparadores()
    {
        var offenders = new List<string>();
        foreach (var root in new[] { "OficinaDiag.Core", "OficinaDiag" })
        {
            var dir = Path.Combine(RepoRoot(), "src", root);
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                var normalized = file.Replace(Path.DirectorySeparatorChar, '/');
                if (normalized.Contains("/bin/") || normalized.Contains("/obj/")) continue;
                if (!normalized.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    && !normalized.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                    && !normalized.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    continue;
                var lines = File.ReadLines(file);
                var lineNumber = 0;
                foreach (var line in lines)
                {
                    lineNumber++;
                    var trimmed = line.TrimStart();
                    // Comentários podem citar formato antigo; a regra é para copy visível.
                    if (trimmed.StartsWith("//", StringComparison.Ordinal)
                        || trimmed.StartsWith("<!--", StringComparison.Ordinal)
                        || trimmed.StartsWith("*", StringComparison.Ordinal))
                        continue;
                    if (line.Contains('·'))
                        offenders.Add($"{root}/{Path.GetFileName(file)}:{lineNumber}");
                }
            }
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void AvisoDePrivacidadeDoEnvioExisteNasQuatroLinguas()
    {
        var d = Dicts();
        var esperado = new Dictionary<string, (string Serial, string Retencao, string Destinatario)>
        {
            ["pt"] = ("número de série", "até 90 dias", "a loja com o código"),
            ["en"] = ("serial number", "up to 90 days", "the shop with code"),
            ["es"] = ("número de serie", "hasta 90 días", "el taller con el código"),
            ["fr"] = ("numéro de série", "jusqu'à 90 jours", "l'atelier avec le code"),
        };
        foreach (var (lang, esperadoEm) in esperado)
        {
            Assert.True(d[lang].TryGetValue("send.privacy.body", out var corpo), lang);
            Assert.Contains("{0}", corpo);
            Assert.Contains("OficinaOS Cloud", corpo);
            Assert.Contains(esperadoEm.Serial, corpo);
            Assert.Contains(esperadoEm.Retencao, corpo);
            Assert.Contains(esperadoEm.Destinatario, corpo);
            Assert.False(string.IsNullOrWhiteSpace(d[lang]["send.privacy.title"]));
            Assert.False(string.IsNullOrWhiteSpace(d[lang]["send.privacy.link"]));
            Assert.False(string.IsNullOrWhiteSpace(d[lang]["send.privacy.consent"]));
        }
    }

    [Fact]
    public void PseudoLocaleXXEsticaTextoEPreservaPlaceholders()
    {
        var anterior = L10n.Current;
        try
        {
            L10n.Set("pt");
            var pt = L10n.T("status.unauthorized");
            L10n.Set("xx");
            var xx = L10n.T("status.unauthorized");
            Assert.Contains("{0}", xx);
            Assert.StartsWith("⟦", xx);
            Assert.EndsWith("⟧", xx);
            Assert.True(xx.Length >= pt.Length * 1.3, $"xx curto demais: {xx.Length} vs {pt.Length}");
        }
        finally { L10n.Set(anterior); }
    }

    [Fact]
    public void BtnESectionNaoTemChromeTerminal()
    {
        var anterior = L10n.Current;
        try
        {
            L10n.Set("pt");
            Assert.Equal(L10n.T("btn.scan"), L10n.Btn("btn.scan"));
            Assert.Equal(L10n.T("results.header"), L10n.Section("results.header"));
            Assert.DoesNotContain("[", L10n.Btn("btn.scan"));
            Assert.DoesNotContain("──", L10n.Section("results.header"));
        }
        finally { L10n.Set(anterior); }
    }

    [Fact]
    public void ClaroEEscuroDefinemOsMesmosXKeyETemasAntigosSairam()
    {
        var themes = Path.Combine(RepoRoot(), "src", "OficinaDiag", "Themes");
        var ns = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        HashSet<string> Keys(string path) =>
            XDocument.Load(path).Descendants()
                .Select(e => e.Attribute(ns + "Key")?.Value)
                .Where(k => k is not null)
                .Select(k => k!)
                .ToHashSet(StringComparer.Ordinal);

        var claro = Keys(Path.Combine(themes, "Claro.xaml"));
        var escuro = Keys(Path.Combine(themes, "Escuro.xaml"));

        Assert.NotEmpty(claro);
        Assert.Empty(claro.Except(escuro));
        Assert.Empty(escuro.Except(claro));
        Assert.False(File.Exists(Path.Combine(themes, "Terminal.xaml")));
        Assert.False(File.Exists(Path.Combine(themes, "Win95.xaml")));
        Assert.False(File.Exists(Path.Combine(themes, "Fluent.xaml")));
    }

    [Fact]
    public void NaoHaHexForaDosTemas()
    {
        var dir = Path.Combine(RepoRoot(), "src", "OficinaDiag");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}"))
                continue;
            var match = HexColor.Match(File.ReadAllText(file));
            if (match.Success) offenders.Add($"{Path.GetFileName(file)}:{match.Value}");
        }
        Assert.Empty(offenders);
    }



    [Fact]
    public void TodasAsReferenciasDeRecursoTemDono()
    {
        var dir = Path.Combine(RepoRoot(), "src", "OficinaDiag");
        var shared = new HashSet<string>(StringComparer.Ordinal);
        var implicitStyles = Regex.Matches(File.ReadAllText(Path.Combine(dir, "Themes", "Base.xaml")),
                @"<Style TargetType=""(\w+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(dir, "*.xaml", SearchOption.AllDirectories))
        {
            var normalized = file.Replace(Path.DirectorySeparatorChar, '/');
            if (!normalized.Contains("/Themes/") && !normalized.Contains("/Assets/")) continue;
            foreach (Match match in XamlKey.Matches(File.ReadAllText(file)))
                shared.Add(match.Groups[1].Value);
        }

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.xaml", SearchOption.AllDirectories))
        {
            var normalized = file.Replace(Path.DirectorySeparatorChar, '/');
            if (normalized.Contains("/bin/") || normalized.Contains("/obj/")) continue;
            var text = File.ReadAllText(file);
            var local = XamlKey.Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match match in ResourceReference.Matches(text))
            {
                var key = match.Groups[1].Value;
                // «{x:Type …}» é o estilo implícito de um controlo: tem de existir em Themes.
                if (key.StartsWith("{x:Type ", StringComparison.Ordinal))
                {
                    if (!implicitStyles.Contains(key["{x:Type ".Length..].TrimEnd('}')))
                        offenders.Add($"{Path.GetFileName(file)}:{key}");
                    continue;
                }
                if (!shared.Contains(key) && !local.Contains(key))
                    offenders.Add($"{Path.GetFileName(file)}:{key}");
            }
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void TextosSemanticosTemContrasteAaNosDoisTemas()
    {
        var themes = Path.Combine(RepoRoot(), "src", "OficinaDiag", "Themes");
        var ns = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var foregrounds = new[]
        {
            "FgBrush", "DimBrush", "BodyDimBrush", "AccentTextBrush",
            "WarningTextBrush", "FailBrush", "SuccessTextBrush",
        };
        var backgrounds = new[] { "BgBrush", "PanelBrush", "HeaderBgBrush", "DetailPanelBrush" };

        foreach (var theme in new[] { "Claro", "Escuro" })
        {
            var colors = XDocument.Load(Path.Combine(themes, theme + ".xaml")).Descendants()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .Select(e => (Key: e.Attribute(ns + "Key")?.Value, Color: e.Attribute("Color")?.Value))
                .Where(x => x.Key is not null && x.Color is { Length: 7 })
                .ToDictionary(x => x.Key!, x => x.Color!, StringComparer.Ordinal);
            foreach (var fg in foregrounds)
            foreach (var bg in backgrounds)
            {
                var ratio = ContrastRatio(colors[fg], colors[bg]);
                Assert.True(ratio >= 4.5, $"{theme}: {fg}/{bg} = {ratio:0.00}:1");
            }
            Assert.True(ContrastRatio(colors["FocusBrush"], colors["BgBrush"]) >= 3.0, theme + ": Focus/Bg");
            Assert.True(ContrastRatio(colors["FocusBrush"], colors["PanelBrush"]) >= 3.0, theme + ": Focus/Panel");
            Assert.True(ContrastRatio(colors["OnAccentBrush"], colors["AccentActionBrush"]) >= 4.5, theme + ": OnAccent/AccentAction");
            Assert.True(ContrastRatio(colors["OnAccentBrush"], colors["PassBrush"]) >= 4.5, theme + ": OnAccent/Pass");
            Assert.True(ContrastRatio(colors["MarkerTextBrush"], colors["MarkerBrush"]) >= 4.5, theme + ": MarkerText/Marker");
        }
    }

    private static double ContrastRatio(string first, string second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        if (a < b) (a, b) = (b, a);
        return (a + 0.05) / (b + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        double Channel(int offset)
        {
            var c = Convert.ToInt32(hex.Substring(offset, 2), 16) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    /// <summary>Sobe do bin/ do teste até à raiz do repositório.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "OficinaDiag", "Themes")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("raiz do repositório não encontrada a partir de " + AppContext.BaseDirectory);
    }
}
