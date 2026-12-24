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
