using OficinaDiag.Devices;
using OficinaDiag.Grading;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Regressão do review: críticos presentes mas sem leitura real não dão grau.</summary>
public sealed class GraderCriticalReadTests
{
    [Fact]
    public void ScanParcial_CriticosSoSkipped_FicaSemGrau()
    {
        // Bootloader «skipped» (prop ausente neste modelo) é uma tentativa
        // sem medição — com scan cortado pelo orçamento e sem IMEI/bateria,
        // a presença da chave não pode transformar isto em grau B.
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "warn", "incompleto");
        r.Set("identity.model", "info", "SM-A105FN");
        r.Set("security.bootloader", "skipped", "não verificável neste modelo");
        r.Set("security.selinux", "pass", "Enforcing");
        var g = Grader.Compute(r);
        Assert.Equal("—", g.Grade);
        Assert.Contains(g.Reasons, x => x.Contains("checks críticos"));
    }

    [Fact]
    public void ScanParcial_CriticoComLeituraReal_MantemTetoB()
    {
        // Mesmo cenário mas a bateria foi MEDIDA — há base para o teto B.
        var r = new DeviceReport { Platform = "android" };
        r.Set("scan", "warn", "incompleto");
        r.Set("identity.model", "info", "SM-A105FN");
        r.Set("security.bootloader", "skipped", "não verificável neste modelo");
        r.Set("battery.health", "pass", "good");
        var g = Grader.Compute(r);
        Assert.Equal("B", g.Grade);
    }
}
