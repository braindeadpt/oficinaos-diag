using System.Xml.Linq;
using OficinaDiag.Ui;
using Xunit;

namespace OficinaDiag.Tests;

public class DialogMathTests
{
    private static MonitorFisico Ecra(double x, double y, double w, double h, double escala, bool principal = false) =>
        new(new RetanguloPx(x, y, w, h), escala, principal);

    private static void Dentro(RetanguloPx area, RetanguloPx r)
    {
        Assert.True(r.Left >= area.Left && r.Top >= area.Top, $"{r} começa fora de {area}");
        Assert.True(r.Right <= area.Right + 1 && r.Bottom <= area.Bottom + 1, $"{r} acaba fora de {area}");
    }

    [Theory]
    [InlineData(1366, 728, 1.00)]
    [InlineData(1366, 720, 1.25)]
    [InlineData(1366, 720, 1.50)]
    [InlineData(1920, 1010, 1.75)]
    [InlineData(3440, 1392, 1.00)]
    [InlineData(3840, 2080, 2.00)]
    public void ODialogoCabeNoEcraEFicaCentradoNoDono(double w, double h, double escala)
    {
        var ecra = Ecra(0, 0, w, h, escala, principal: true);
        // AppManager: o maior diálogo da app.
        var l = DialogMath.Limites(ecra, 660, 500, double.PositiveInfinity, double.PositiveInfinity);

        Assert.Equal(w / escala, l.MaxWidth, 6);
        Assert.Equal(h / escala, l.MaxHeight, 6);
        Assert.True(l.MinWidth <= l.MaxWidth && l.MinHeight <= l.MaxHeight);

        var largura = Math.Min(940, l.MaxWidth) * escala;
        var altura = Math.Min(660, l.MaxHeight) * escala;
        var dono = new RetanguloPx(w / 4, h / 4, w / 2, h / 2);
        var r = DialogMath.Centrar(ecra.Trabalho, dono, largura, altura);

        Dentro(ecra.Trabalho, r);
        Assert.InRange(r.Left + r.Width / 2 - w / 2, -1.0, 1.0);
    }

    [Fact]
    public void UmLimiteMaisApertadoJaPedidoManda()
    {
        var l = DialogMath.Limites(Ecra(0, 0, 1920, 1040, 1), 420, 320, 540, 400);
        Assert.Equal(540, l.MaxWidth);
        Assert.Equal(400, l.MaxHeight);
    }

    [Fact]
    public void OMinimoCedeQuandoNaoCabe()
    {
        var l = DialogMath.Limites(Ecra(0, 0, 1366, 660, 1.5), 540, 520,
            double.PositiveInfinity, double.PositiveInfinity);
        Assert.Equal(440, l.MinHeight, 6);
        Assert.Equal(540, l.MinWidth);
    }

    [Fact]
    public void MonitorSecundarioAEsquerdaComCoordenadasNegativas()
    {
        var area = new RetanguloPx(-1920, -200, 1920, 1040);
        var r = DialogMath.Centrar(area, new RetanguloPx(-1900, -190, 600, 400), 930, 990);
        Dentro(area, r);
        Assert.Equal(-1920, r.Left);
    }

    [Theory]
    [InlineData(72, 0, 1848, 1080)]  // barra à esquerda
    [InlineData(0, 0, 1848, 1080)]   // barra à direita
    [InlineData(0, 40, 1920, 1040)]  // barra em cima
    public void ABarraDeTarefasFicaDeFora(double x, double y, double w, double h)
    {
        var area = new RetanguloPx(x, y, w, h);
        Dentro(area, DialogMath.Encostar(area, new RetanguloPx(-50, -50, 800, 600)));
        Dentro(area, DialogMath.Encostar(area, new RetanguloPx(5000, 5000, 800, 600)));
        Dentro(area, DialogMath.Centrar(area, new RetanguloPx(0, 0, 100, 100), 800, 600));
    }

    [Fact]
    public void MaiorDoQueAAreaFicaComOTituloAVista()
    {
        var r = DialogMath.Encostar(new RetanguloPx(0, 0, 800, 400), new RetanguloPx(100, 100, 900, 600));
        Assert.Equal(0, r.Left);
        Assert.Equal(0, r.Top);
    }

    // Principal a 100% e, à direita, um portátil a 150%.
    private static readonly MonitorFisico[] Dois =
    [
        new(new RetanguloPx(0, 0, 1920, 1040), 1.0, true),
        new(new RetanguloPx(1920, 0, 1920, 1032), 1.5),
    ];

    [Fact]
    public void GravarERepororNoMonitorDeOutraEscalaDevolveAMesmaCaixa()
    {
        var janela = new RetanguloPx(2400, 60, 1350, 900);
        var gravada = DialogMath.ParaGravar(janela, 1.5, 1.0);
        Assert.Equal(new CaixaGravada(2400, 60, 900, 600), gravada);

        var reposta = DialogMath.Repor(Dois, gravada);
        Assert.NotNull(reposta);
        Assert.Equal(1.5, reposta.Value.Monitor.Escala);
        Assert.Equal(janela, reposta.Value.Posicao);
        Assert.Equal(900, reposta.Value.Width);
    }

    [Fact]
    public void MonitorDesligadoNaoRepoe()
    {
        var gravada = DialogMath.ParaGravar(new RetanguloPx(2400, 60, 1350, 900), 1.5, 1.0);
        Assert.Null(DialogMath.Repor([Dois[0]], gravada));
    }

    [Fact]
    public void RepoeNumMonitorAEsquerdaComPrincipalA150()
    {
        MonitorFisico[] monitores =
        [
            new(new RetanguloPx(0, 0, 1920, 1032), 1.5, true),
            new(new RetanguloPx(-2560, 0, 2560, 1400), 1.0),
        ];
        var janela = new RetanguloPx(-2000, 100, 1200, 800);
        var reposta = DialogMath.Repor(monitores, DialogMath.ParaGravar(janela, 1.0, 1.5));
        Assert.NotNull(reposta);
        Assert.Equal(janela.Left, reposta.Value.Posicao.Left, 6);
        Assert.Equal(janela.Width, reposta.Value.Posicao.Width, 6);
    }

    [Fact]
    public void CaixaCorrompidaOuSemMonitoresNaoRepoe()
    {
        Assert.Null(DialogMath.Repor(Dois, new CaixaGravada(double.NaN, 0, 900, 600)));
        Assert.Null(DialogMath.Repor(Dois, new CaixaGravada(0, 0, 0, 600)));
        Assert.Null(DialogMath.Repor([], new CaixaGravada(0, 0, 900, 600)));
    }

    [Theory]
    [InlineData(911, 440, 1.0)]
    [InlineData(1280, 800, 1.0)]
    [InlineData(1920, 1080, 1.5)]
    [InlineData(2560, 1440, 1.8)]
    [InlineData(3440, 1440, 1.8)]
    public void OModoClienteCresceComOEcraSemPassarDoMaximo(double w, double h, double esperado) =>
        Assert.Equal(esperado, DialogMath.EscalaCliente(w, h), 3);

    [Fact]
    public void AAppDeclaraEscalaPorMonitor()
    {
        var projeto = XDocument.Parse(Repo.Read("src", "OficinaDiag", "OficinaDiag.csproj"));
        var nome = Assert.Single(projeto.Descendants("ApplicationManifest")).Value;
        var manifesto = XDocument.Parse(Repo.Read("src", "OficinaDiag", nome));

        XNamespace ws2016 = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";
        XNamespace ws2005 = "http://schemas.microsoft.com/SMI/2005/WindowsSettings";
        XNamespace asm3 = "urn:schemas-microsoft-com:asm.v3";
        Assert.StartsWith("PerMonitorV2", Assert.Single(manifesto.Descendants(ws2016 + "dpiAwareness")).Value);
        Assert.Equal("true/pm", Assert.Single(manifesto.Descendants(ws2005 + "dpiAware")).Value);
        var nivel = Assert.Single(manifesto.Descendants(asm3 + "requestedExecutionLevel"));
        Assert.Equal("asInvoker", (string?)nivel.Attribute("level"));
    }
}
