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

    // Decisão do dono (2026-12-24): o Diag trata a pessoa por «tu», também nos ecrãs do
    // cliente. Só palavras que o tratamento por «tu» nunca usa. As que também são
    // substantivos ou terceira pessoa (toque, peça, pode, sua) ficam de fora.
    private static readonly Regex PorVoce = new(
        @"\b(você|consigo|lhe|seus?|abane|abra|aguarde|ajuste|aplique|ative|atualize|aumente|autorize|avalie|avise|"
        + "carregue|clique|cole|coloque|comece|confira|confirme|contacte|continue|copie|corrija|deixe|desative|"
        + "desbloqueie|descreva|desfaça|desligue|diga|encurte|envie|escolha|espere|execute|experimente|fale|faça|"
        + "feche|gere|guarde|imprima|incline|inicie|introduza|leia|liberte|ligue|mantenha|marque|meça|olhe|pegue|"
        + "procure|reabra|registe|reinicie|reinstale|repita|reponha|responda|restaure|retome|revise|saia|"
        + @"selecione|siga|tenha|tente|termine|troque|use|utilize|veja|verifique|volte)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void TextosPortuguesesTratamPorTu()
    {
        var textos = JsonSerializer.Deserialize<Dictionary<string, string>>(
            Repo.Read("src", "OficinaDiag.Core", "Localization", "pt.json"))!;
        // Nas páginas que abrem no telemóvel, o português vem antes do inglês.
        foreach (var pagina in new[] { "device-test.html", "perf-test.html" })
        {
            var html = Repo.Read("src", "OficinaDiag.Core", "Tests", "wwwroot", pagina);
            var fim = html.IndexOf("en: {", StringComparison.Ordinal);
            Assert.True(fim > 0, pagina);
            textos[pagina] = html[..fim].Replace("'use strict'", "");
        }

        var falhas = textos.SelectMany(par => PorVoce.Matches(par.Value).Select(m => $"{par.Key}: {m.Value}")).ToList();

        Assert.True(falhas.Count == 0, string.Join(", ", falhas));
    }
}
