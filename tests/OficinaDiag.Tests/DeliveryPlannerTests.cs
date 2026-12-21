using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Comparação antes/agora do separador Entregar DG-UX3.</summary>
public sealed class DeliveryPlannerTests
{
    [Fact]
    public void SemScanAnteriorTemEntregaveisMasSemComparacao()
    {
        var current = new DeviceReport();

        var plan = DeliveryPlanner.Build(current, null);

        Assert.False(plan.HasPrevious);
        Assert.Null(plan.PreviousAt);
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void EntregaRegistadaApareceMesmoSemScanAnterior()
    {
        var current = new DeviceReport();
        current.Set("service.delivery", "info", "01-02-2026 15:30", "Aparelho entregue ao cliente");

        var plan = DeliveryPlanner.Build(current, null);

        Assert.True(plan.Delivered);
        Assert.Equal("01-02-2026 15:30", plan.DeliveredAt);
    }

    [Fact]
    public void ReparacaoDoEcraApareceComoMelhoriaConfirmada()
    {
        var before = new DeviceReport();
        before.Set("checklist.screen_visual", "fail", "vidro rachado");
        var now = new DeviceReport();
        now.Set("checklist.screen_visual", "pass", "sem danos");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.screen");
        Assert.Equal("vidro rachado", row.Before);
        Assert.Equal("sem danos", row.Now);
        Assert.True(row.Improved);
    }

    [Fact]
    public void BateriaComMaisCiclosESaudeMelhoraNaComparacao()
    {
        var before = new DeviceReport();
        before.Set("battery.capacity", "fail", "68%");
        var now = new DeviceReport();
        now.Set("battery.capacity", "pass", "100%");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.battery");
        Assert.Contains("68%", row.Before);
        Assert.Contains("100%", row.Now);
        Assert.True(row.Improved);
    }

    [Fact]
    public void TemperaturaMaisBaixaEMelhoria()
    {
        var before = new DeviceReport();
        before.Set("battery.temp", "warn", "43.5 °C");
        var now = new DeviceReport();
        now.Set("battery.temp", "pass", "31.2 °C");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.temperature");
        Assert.True(row.Improved);
    }

    [Fact]
    public void TestesPassamAContarPassadosNoScanAtual()
    {
        var before = new DeviceReport();
        before.Set("test.touch", "fail", "falhou");
        var now = new DeviceReport();
        now.Set("test.touch", "pass", "ok");
        now.Set("test.screen", "pass", "ok");
        now.Set("speaker", "pass", "som ok");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.tests");
        Assert.False(row.Improved);
        Assert.NotEqual(row.Before, row.Now);
    }

    [Theory]
    [InlineData("fail", DeliveryVerdict.Persistent)]
    [InlineData("skipped", DeliveryVerdict.RetestNeeded)]
    [InlineData("pass", DeliveryVerdict.Verified)]
    [InlineData("warn", DeliveryVerdict.Improved)]
    public void ComparaOMesmoTeste(string status, DeliveryVerdict expected)
    {
        var before = new DeviceReport();
        before.Set("test.touch", "fail", "falha");
        var now = new DeviceReport();
        now.Set("test.touch", status, status);
        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "test.touch");
        Assert.Equal(expected, row.Verdict);
        Assert.Equal(status is "pass" or "warn", row.Improved);
    }

    [Fact]
    public void OutroTesteAprovadoNaoConfirmaToque()
    {
        var before = new DeviceReport();
        before.Set("test.touch", "fail", "falha");
        var now = new DeviceReport();
        now.Set("test.screen", "pass", "imagem");
        var plan = DeliveryPlanner.Build(now, before);
        Assert.False(plan.HasVerifiedImprovement);
        Assert.Equal(DeliveryVerdict.RetestNeeded,
            Assert.Single(plan.Rows, r => r.TestKey == "test.touch").Verdict);
    }

    [Fact]
    public void AgravamentoNaoContaComoMelhoria()
    {
        var before = new DeviceReport();
        before.Set("test.touch", "warn", "aviso");
        var now = new DeviceReport();
        now.Set("test.touch", "fail", "falha");
        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "test.touch");
        Assert.Equal(DeliveryVerdict.Worsened, row.Verdict);
        Assert.False(row.Improved);
    }

    [Fact]
    public void TesteManualTransportadoPrecisaDeNovaMedicao()
    {
        var before = new DeviceReport();
        before.Set("test.touch", "fail", "falha");
        var now = new DeviceReport();
        now.PreserveManualFrom(before);
        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "test.touch");
        Assert.Equal(DeliveryVerdict.RetestNeeded, row.Verdict);
        Assert.False(row.Improved);
    }

    [Fact]
    public void ComparacaoTraduzEstadosDeBateriaESemLeituraNaoUsaTravessao()
    {
        var before = new DeviceReport();
        before.Set("battery.health", "warn", "overheat");
        var now = new DeviceReport();
        now.Set("battery.health", "pass", "good");

        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "battery.health");

        Assert.Equal("Sobreaquecida", row.Before);
        Assert.Equal("Boa", row.Now);

        var semAgora = new DeviceReport();
        var rowSemLeitura = Assert.Single(DeliveryPlanner.Build(semAgora, before).Rows,
            r => r.TestKey == "battery.health");
        Assert.Equal(L10n.T("delivery.noReading"), rowSemLeitura.Now);
        Assert.DoesNotContain("—", rowSemLeitura.Now);
    }
}
