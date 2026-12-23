using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O botão "ok" do checklist levava a chave `chk.ok`, que não existia: em PT
/// saía literal e o resto do ecrã vinha traduzido. Um `L10n.T` sem chave cai
/// para o próprio nome, por isso é fácil não dar por isso — este teste lê as
/// chaves usadas na app e exige-as nos dois idiomas.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class L10nTests
{
    [Fact]
    public void TodaAChaveUsadaNaAppEstaTraduzidaNasQuatroLinguas()
    {
        var chaves = ChavesUsadas().Distinct().OrderBy(k => k).ToList();
        Assert.NotEmpty(chaves);

        var anterior = L10n.Current;
        var faltam = new List<string>();
        try
        {
            foreach (var idioma in new[] { "pt", "en", "es", "fr" })
            {
                L10n.Set(idioma);
                foreach (var chave in chaves)
                    // T cai para o próprio nome quando a chave não existe.
                    if (L10n.T(chave) == chave) faltam.Add($"{idioma}:{chave}");
            }
        }
        finally { L10n.Set(anterior); }

        Assert.True(faltam.Count == 0,
            "chaves sem tradução: " + string.Join(", ", faltam));
    }

    [Fact]
    public void ChecklistPorZonasTemTodasAsChavesTraduzidasNasQuatroLinguas()
    {
        var chaves = Grading.ZoneChecklist.Items
            .SelectMany(item => new[] { item.TitleKey, item.HintKey })
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        var anterior = L10n.Current;
        var faltam = new List<string>();
        try
        {
            foreach (var idioma in new[] { "pt", "en", "es", "fr" })
            {
                L10n.Set(idioma);
                foreach (var chave in chaves)
                    if (L10n.T(chave) == chave) faltam.Add($"{idioma}:{chave}");
            }
        }
        finally { L10n.Set(anterior); }

        Assert.True(faltam.Count == 0,
            "chaves do checklist por zonas sem tradução: " + string.Join(", ", faltam));
    }

    [Fact]
    public void FicheirosJsonDeTraducaoExistemSemChavesDuplicadas()
    {
        foreach (var lang in L10n.Languages)
        {
            var caminho = Repo.Path("src", "OficinaDiag.Core", "Localization", $"{lang}.json");
            Assert.True(File.Exists(caminho), $"ficheiro de tradução em falta: {caminho}");

            var bytes = File.ReadAllBytes(caminho);
            var reader = new Utf8JsonReader(bytes);
            Assert.True(reader.Read());
            Assert.Equal(JsonTokenType.StartObject, reader.TokenType);

            var vistas = new HashSet<string>(StringComparer.Ordinal);
            var duplicadas = new List<string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                Assert.Equal(JsonTokenType.PropertyName, reader.TokenType);
                var chave = reader.GetString()!;
                if (!vistas.Add(chave))
                    duplicadas.Add(chave);
                Assert.True(reader.Read());
                Assert.Equal(JsonTokenType.String, reader.TokenType);
            }
            Assert.NotEmpty(vistas);
            Assert.Empty(duplicadas);
        }
    }

    /// <summary>
    /// Decisão do dono: o Diag trata a pessoa por «você». Os imperativos de
    /// «tu» são fáceis de reintrozir porque vários coincidem com a 3ª pessoa
    /// («liga», «usa», «toca»); este teste lê o dicionário PT embutido e falha
    /// nas formas mais comuns quando aparecem como instrução.
    /// </summary>
    [Fact]
    public void PtNaoUsaImperativosDeTu()
    {
        var caminho = Repo.Path("src", "OficinaDiag.Core", "Localization", "pt.json");
        Assert.True(File.Exists(caminho), "ficheiro PT do L10n não encontrado");
        var pt = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(caminho));
        Assert.NotNull(pt);
        Assert.NotEmpty(pt);

        var falhas = new List<string>();
        foreach (var (chave, valor) in pt)
        {
            foreach (var (nome, padrao) in ImperativosTu)
                if (padrao.IsMatch(valor))
                    falhas.Add($"{chave}: {nome}");
        }

        Assert.True(falhas.Count == 0,
            "imperativos/tratamento de «tu» em PT: " + string.Join(", ", falhas));
    }

    private static readonly (string Nome, Regex Padrao)[] ImperativosTu =
    [
        // No início da frase/linha ou depois de travessão/numeração — em PT-PT
        // estas formas são imperativo de «tu»; «você» usa ligue/use/toque/etc.
        ("Liga", InstrucaoTu("liga")),
        ("Usa", InstrucaoTu("usa")),
        ("Espera", InstrucaoTu("espera")),
        ("Toca", InstrucaoTu("toca")),
        ("Abre", InstrucaoTu("abre")),
        ("Tenta", InstrucaoTu("tenta")),
        ("Mede", InstrucaoTu("mede")),
        ("Corre", InstrucaoTu("corre")),
        ("Observa", InstrucaoTu("observa")),
        ("Confirma", InstrucaoTu("confirma")),
        ("Desbloqueia", InstrucaoTu("desbloqueia")),
        ("Aceita", InstrucaoTu("aceita")),
        ("Repete", InstrucaoTu("repete")),
        ("Fecha", InstrucaoTu("fecha")),
        ("Inicia", InstrucaoTu("inicia")),
        // A forma minúscula no meio da frase é o caso típico («ativa a depuração»).
        ("ativa a", new Regex("(?i)(?<![\\p{L}])ativa\\s+a\\s", RegexOptions.CultureInvariant)),
        // Formas explicitamente de 2ª pessoa — não dependem de contexto.
        ("2ª pessoa", new Regex("(?i)(?<![\\p{L}])(?:podes|queres|continuas|introduzires|escolheres|veres|fechares|confirmas|retomas|desfazes|teu|teus|tua|tuas|contigo)(?![\\p{L}])|deu-te|não\\s+uses\\b|(?<![\\p{L}])encurta(?:s)?(?:-(?:o|a|os|as|lhe|lhes))?\\b", RegexOptions.CultureInvariant)),
    ];

    private static Regex InstrucaoTu(string verbo) => new(
        "(?im)(^|[—–-]\\s*|\\d+\\.\\s*)" + verbo + "\\s",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Literais passados a `L10n.T/F/Btn/Section` no projeto WPF. Apanha também
    /// os ternários (`L10n.T(x ? "a" : "b")`), que um regex por chamada perdia.
    /// </summary>
    private static IEnumerable<string> ChavesUsadas()
    {
        var chamada = new Regex(@"L10n\.(?:T|F|Btn|Section)\((.*?)\)", RegexOptions.Singleline);
        var literal = new Regex("\"([a-z][a-z0-9]*(?:\\.[a-z0-9]+)+)\"");

        var dir = Repo.Path("src", "OficinaDiag");
        foreach (var ficheiro in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            if (ficheiro.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var codigo = File.ReadAllText(ficheiro);
            foreach (Match m in chamada.Matches(codigo))
                foreach (Match k in literal.Matches(m.Groups[1].Value))
                    yield return k.Groups[1].Value;
        }
    }
}
