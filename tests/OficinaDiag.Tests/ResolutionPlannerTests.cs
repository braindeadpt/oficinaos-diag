using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Regras puras do separador Resolver DG-UX3.</summary>
public sealed class ResolutionPlannerTests
{
    [Fact]
    public void SemEvidenciaNaoInventaPassos()
    {
        var plan = ResolutionPlanner.Build(new DeviceReport());

        Assert.Empty(plan.Software);
        Assert.Empty(plan.Hardware);
    }

    [Fact]
    public void CalorMedidoPropoePassosReversiveis()
    {
        var report = new DeviceReport();
        report.Set("perf.thermal", "warn", "aqueceu");

        var plan = ResolutionPlanner.Build(report);

        var finding = Assert.Single(plan.Software);
        Assert.Equal("thermal", finding.Key);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.CloseBackgroundApps);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.BatterySaver);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.ClearSelectedCaches && a.TechnicianOnly);
    }

    [Fact]
    public void PassosEscolhidosViramInputsDaReceitaAuditada()
    {
        var inputs = ResolutionPlanner.RecipeInputs([
            ResolverAction.CloseBackgroundApps,
            ResolverAction.BatterySaver,
        ]);

        Assert.Equal(true, inputs["killall"]);
        Assert.Equal("on", inputs["saver"]);
        Assert.Equal(false, inputs["trim"]);
        Assert.Equal(false, inputs["animoff"]);
    }

    [Fact]
    public void ArmazenamentoQuaseCheioPropoeLimpeza()
    {
        var report = new DeviceReport();
        report.Set("storage", "info", "97% usado");

        var plan = ResolutionPlanner.Build(report);

        var finding = Assert.Single(plan.Software);
        Assert.Equal("storage", finding.Key);
        Assert.Contains(finding.Actions, a => a.Action == ResolverAction.TrimCaches);
    }

    [Fact]
    public void ToqueFalhadoEntraComoOrcamentoFisico()
    {
        var report = new DeviceReport();
        report.Set("test.touch", "fail", "zona morta");

        var plan = ResolutionPlanner.Build(report);

        var hardware = Assert.Single(plan.Hardware);
        Assert.Equal("screen", hardware.Key);
    }

    [Fact]
    public void ItemFisicoTemChaveManualPreservadaNoRelatorio()
    {
        Assert.Equal("service.quote.screen", ResolutionPlanner.QuoteKey("screen"));
        Assert.True(DeviceReport.IsManualKey(ResolutionPlanner.QuoteKey("screen")));
    }
}
