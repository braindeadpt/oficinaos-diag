using OficinaDiag.Ui;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Repartição do ecrã: a lista, o conteúdo e o assistente têm de caber em qualquer janela.</summary>
public sealed class ShellLayoutTests
{
    [Theory]
    [InlineData(684)]   // janela mínima de 700
    [InlineData(895)]   // 1366×768 a 150 %
    [InlineData(1077)]  // 1366×768 a 125 %
    [InlineData(1264)]  // janela de 1280
    [InlineData(1350)]  // 1366×768 a 100 %
    [InlineData(1904)]  // 1920×1080
    [InlineData(2544)]  // 2560×1440
    [InlineData(3424)]  // 3440×1440
    public void ConteudoFicaSempreComEspacoParaLer(double largura)
    {
        var assistente = ShellLayout.AssistantDocked(largura) ? ShellLayout.AssistantWidth(largura) : 0;
        var diagnostico = largura - assistente;
        var conteudo = diagnostico - ShellLayout.AreasWidth(diagnostico);
        Assert.True(conteudo >= 480, $"{largura}: sobram {conteudo} para o conteúdo");
    }

    [Theory]
    [InlineData(684)]
    [InlineData(320)]
    [InlineData(1239)]
    public void AssistenteAbertoPorCimaDeixaVerParteDoEcra(double largura)
    {
        Assert.False(ShellLayout.AssistantDocked(largura));
        Assert.True(ShellLayout.AssistantWidth(largura) < largura);
    }

    [Fact]
    public void JanelaDe1280JaTemOAssistenteAoLado() => Assert.True(ShellLayout.AssistantDocked(1264));

    [Theory]
    [InlineData(400, 3, 1)]
    [InlineData(620, 3, 2)]
    [InlineData(1400, 3, 3)]
    [InlineData(3000, 9, 4)]
    [InlineData(900, 0, 1)]
    [InlineData(0, 2, 1)]
    public void MedicoesPorLinha(double largura, int quantas, int esperado) =>
        Assert.Equal(esperado, ShellLayout.MeasureColumns(largura, quantas));

    [Theory]
    [InlineData(620, 3, 3)]
    [InlineData(400, 3, 2)]
    [InlineData(150, 3, 1)]
    public void MedicoesResumidasCabemMaisPorLinha(double largura, int quantas, int esperado) =>
        Assert.Equal(esperado, ShellLayout.MeasureColumns(largura, quantas, brief: true));

    [Theory]
    [InlineData(492, true, false)]   // 1366×768
    [InlineData(552, true, false)]   // 1920×1080 a 125 %
    [InlineData(712, true, false)]   // janela de 1440×860
    [InlineData(736, false, false)]  // 1920×1080 a 100 %
    [InlineData(1042, false, true)]  // 2560×1440
    public void AlturaDecideQuantoSeAperta(double altura, bool baixa, bool alta)
    {
        Assert.Equal(baixa, ShellLayout.Low(altura));
        Assert.Equal(alta, ShellLayout.Tall(altura));
    }
}
