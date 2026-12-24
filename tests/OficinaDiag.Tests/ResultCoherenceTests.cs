using OficinaDiag.Devices;
using OficinaDiag.Grading;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Achado 22: ecrã, relatório e registo leem a mesma nota e as mesmas contagens.</summary>
public sealed class ResultCoherenceTests
{
    private static DeviceReport ScanTipico()
    {
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "pass", "completo");
        r.Set("identity.model", "info", "SM-A105FN");
        r.Set("os.version", "info", "11");
        r.Set("battery.level", "info", "85%");
        r.Set("battery.capacity", "pass", "91%", "capacidade estimada");
        r.Set("power.charge", "pass", "sim", "porta e cabo a carregar");
        r.Set("device.wifi", "pass", "sim", "Wi-Fi responde");
        r.Set("device.bluetooth", "pass", "sim", "Bluetooth responde");
        r.Set("security.bootloader", "pass", "locked", "bootloader bloqueado");
        r.Set("storage", "info", "20 GB livres de 32 GB", "espaço livre");
        return r;
    }

    [Fact]
    public void NotaEContagensDoEcraSaoAsDoGrader()
    {
        var r = ScanTipico();

        var grade = Grader.Compute(r);
        var state = DeviceStatePresenter.Build(r);

        Assert.Equal(grade.Grade, state.FunctionalGrade.Letter);
        Assert.Equal(grade.Provisional, state.FunctionalGrade.Provisional);
        Assert.Equal(grade.TestedCount, state.Tested);
        Assert.Equal(grade.TotalTests, state.Total);
        Assert.Equal("B", grade.Grade);
        Assert.True(grade.Provisional);
        Assert.Equal(5, grade.TestedCount);
        Assert.Equal(6, grade.TotalTests);
    }

    [Fact]
    public void VeredictoUsaAUnidadeTestesEMesmaContagemDoEcra()
    {
        var r = ScanTipico();

        var grade = Grader.Compute(r);
        var state = DeviceStatePresenter.Build(r);

        Assert.Contains("5 de 6 testes", grade.Verdict);
        Assert.DoesNotContain("verificações", grade.Verdict);
        Assert.Contains("5 de 6 testes", state.Subtitle);
    }

    [Fact]
    public void FalhaCriticaTemOMesmoGrauNoEcraENoRelatorio()
    {
        var r = ScanTipico();
        r.Set("test.touch", "fail", "30/60 zonas", "parte do ecrã não responde");

        var grade = Grader.Compute(r);
        var state = DeviceStatePresenter.Build(r);

        Assert.Equal("D", grade.Grade);
        Assert.Equal(grade.Grade, state.FunctionalGrade.Letter);
        Assert.Equal(grade.TestedCount, state.Tested);
        Assert.Equal(grade.TotalTests, state.Total);
    }

    [Fact]
    public void LeituraCompletaFechaCoberturaENota()
    {
        var r = ScanTipico();
        r.Set("test.touch", "pass", "60/60 zonas", "ecrã responde em toda a área");

        var grade = Grader.Compute(r);
        var state = DeviceStatePresenter.Build(r);

        Assert.Equal("A", grade.Grade);
        Assert.False(grade.Provisional);
        Assert.Equal(grade.Grade, state.FunctionalGrade.Letter);
        Assert.Equal(grade.Provisional, state.FunctionalGrade.Provisional);
        Assert.Equal(grade.TotalTests, grade.TestedCount);
    }

    [Fact]
    public void RegistoDoScanUsaTestesENaoChecksCrus()
    {
        Assert.Equal("scan completo: 5 de 6 testes feitos", L10n.F("log.scan.done", 5, 6));
        Assert.Equal("scan parcial: 5 de 6 testes feitos (orçamento)", L10n.F("log.scan.partial", 5, 6, "orçamento"));
    }
}
