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
        Assert.True(row.Improved);
        Assert.NotEqual(row.Before, row.Now);
    }
}
