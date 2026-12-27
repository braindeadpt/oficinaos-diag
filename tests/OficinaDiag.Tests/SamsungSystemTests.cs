using OficinaDiag.Firmware;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>A última versão oficial de um Samsung: a ordem é a da lista, e o que não se sabe não se propõe.</summary>
public sealed class SamsungSystemTests
{
    // Resposta real para um Galaxy A10 português, encurtada.
    private const string Lista = """
        Latest Stable Version:
        A105FNXXS9CWB1/A105FNOXM9CWB1/A105FNXXS9CWB1/A105FNXXS9CWB1

        Previous Stable Versions (sorted from new to old):
        A105FNXXS8CVH1/A105FNOXM8CVH1/A105FNXXS8CVH1/A105FNXXS8CVH1
        A105FNXXU5BTK1/A105FNOXM5BTK1/A105FNXXU5BTK1/A105FNXXU5BTK1

        Beta Versions:
        A105FNXXU9ZZZ1/A105FNOXM9ZZZ1/A105FNXXU9ZZZ1/A105FNXXU9ZZZ1
        """;

    [Theory]
    [InlineData("A105FNXXS9CWB1", SamsungSystemOutcome.Current)]
    [InlineData("A105FNXXU5BTK1", SamsungSystemOutcome.Newer)]
    [InlineData("A105FNXXU9ZZZ1", SamsungSystemOutcome.Unknown)] // versão de teste: não se troca
    [InlineData("A105FXXS9CWB1", SamsungSystemOutcome.Unknown)] // sistema de outro modelo
    [InlineData("", SamsungSystemOutcome.Unknown)]
    public void ComparaComAListaOficial(string instalada, SamsungSystemOutcome esperado)
    {
        var resultado = SamsungSystem.Read(0, Lista, "", instalada);
        Assert.Equal(esperado, resultado.Outcome);
        Assert.Equal("A105FNXXS9CWB1", resultado.LatestBuild);
    }

    [Fact]
    public void SemRespostaClara_NaoInventa()
    {
        Assert.Equal(SamsungSystemOutcome.NotFound, SamsungSystem.Read(1, "",
            "ERROR: Failed to fetch version info: No firmware found for SM-A105FN (ZZZ); check the model number", "X").Outcome);
        Assert.Equal(SamsungSystemOutcome.Failed, SamsungSystem.Read(1, "", "ERROR: timed out", "X").Outcome);
        Assert.Equal(SamsungSystemOutcome.Failed, SamsungSystem.Read(0, "", "", "X").Outcome);
        Assert.Equal(SamsungSystemOutcome.Failed, SamsungSystem.Read(0, Lista.Replace("Latest Stable", "Outra"), "", "X").Outcome);
    }

    [Theory]
    [InlineData("SM-A105FN", "TPH", true)]
    [InlineData("SM-A105FN --force", "TPH", false)]
    [InlineData("--force", "TPH", false)]
    [InlineData("Pixel 8", "TPH", false)]
    [InlineData("SM-A105FN", "-a", false)]
    [InlineData("SM-A105FN", "TPH\n", false)]
    [InlineData("SM-A105FN", "", false)]
    public void SoPedeComModeloEPaisValidos(string modelo, string pais, bool aceite) =>
        Assert.Equal(aceite, SamsungSystem.Arguments(modelo, pais) is not null);

    [Theory]
    [InlineData("SM-A105FN", SamsungSystemOutcome.Missing)]
    [InlineData("--erase", SamsungSystemOutcome.Unsupported)]
    public async Task SemAFerramentaOuComModeloEstranho_NaoCulpaAInternet(string model, SamsungSystemOutcome expected)
    {
        var empty = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Equal(expected, (await SamsungSystem.LookAsync(empty, model, "TPH", "A105FNXXS9CWB1", default)).Outcome);
    }
}
