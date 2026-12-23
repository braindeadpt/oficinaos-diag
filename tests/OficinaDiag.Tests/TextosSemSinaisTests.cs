using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O que uma pessoa lê vai em frases normais: sem travessões, pontos médios,
/// setas, emoji, símbolos de texto nem pontos de exclamação, nas quatro línguas.
/// A igualdade de chaves e de marcadores já é verificada em
/// <see cref="L10nAndThemesTests"/>.
/// </summary>
public sealed class TextosSemSinaisTests
{
    // Única exceção: a meia-risca entre dois números é um intervalo (0–100,
    // 5–15 min) e não um travessão.
    private static readonly Regex Intervalo = new(@"(?<=\d)–(?=\d)", RegexOptions.CultureInvariant);

    private static readonly (string Nome, Regex Padrao)[] Proibidos =
    [
        ("travessão ou meia-risca", new Regex(@"[‒-―]", RegexOptions.CultureInvariant)),
        ("hífen a fazer de travessão", new Regex(@"\s-{1,2}\s", RegexOptions.CultureInvariant)),
        ("ponto médio ou marca de lista", new Regex(@"[·•‹›]", RegexOptions.CultureInvariant)),
        ("seta", new Regex(@"->|=>|<-|[←-⇿⟰-⟿⤀-⥿]", RegexOptions.CultureInvariant)),
        ("símbolo de texto", new Regex(@"[×∀-⯿]", RegexOptions.CultureInvariant)),
        // Os emoji fora do plano básico chegam como pares substitutos.
        ("emoji", new Regex(@"[\uD800-\uDFFF️]", RegexOptions.CultureInvariant)),
        ("ponto de exclamação", new Regex(@"[!¡]", RegexOptions.CultureInvariant)),
    ];

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void TextosNaoTemSinaisProibidos(string lingua)
    {
        var textos = JsonSerializer.Deserialize<Dictionary<string, string>>(
            Repo.Read("src", "OficinaDiag.Core", "Localization", $"{lingua}.json"))!;
        Assert.NotEmpty(textos);

        var falhas = (from par in textos
                      let texto = Intervalo.Replace(par.Value, " a ")
                      from proibido in Proibidos
                      where proibido.Padrao.IsMatch(texto)
                      select $"{par.Key}: {proibido.Nome}").ToList();

        Assert.True(falhas.Count == 0, $"{lingua}: " + string.Join(", ", falhas));
    }
}
