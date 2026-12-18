using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Install;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Perfil/primeira utilização, modo técnico e Instalar — DG-UX4.</summary>
public sealed class DGUX4Tests
{
    // ---------- consentimento do modo técnico ----------

    [Fact]
    public void ConsentimentoAusenteNaoEstaAceite()
    {
        var config = new DiagConfig();
        Assert.False(TechnicianConsent.IsAccepted(config));
    }

    [Fact]
    public void ConsentimentoDaVersaoAtualEstaAceite()
    {
        var config = new DiagConfig
        {
            TechnicianConsentAt = DateTimeOffset.Now,
            TechnicianConsentVersion = TechnicianConsent.CurrentTextVersion,
        };
        Assert.True(TechnicianConsent.IsAccepted(config));
    }

    [Fact]
    public void VersaoAntigaVoltaAPerguntar()
    {
        // Se o texto do aviso subir de versão, a aceitação anterior não cobre.
        var config = new DiagConfig
        {
            TechnicianConsentAt = DateTimeOffset.Now.AddDays(-30),
            TechnicianConsentVersion = TechnicianConsent.CurrentTextVersion - 1,
        };
        Assert.False(TechnicianConsent.IsAccepted(config));
    }

    [Fact]
    public void VersaoGuardadaSemDataNaoConta()
    {
        var config = new DiagConfig { TechnicianConsentVersion = TechnicianConsent.CurrentTextVersion };
        Assert.False(TechnicianConsent.IsAccepted(config));
    }

    // ---------- formato do vale ----------

    [Theory]
    [InlineData("OD-AB12-CD34")]
    [InlineData("od-ab12-cd34")] // minúsculas aceites — o servidor normaliza
    [InlineData("OD-0000-0000")]
    public void ValeComFormatoValidoPassa(string voucher)
    {
        Assert.True(VoucherFormat.IsValidOrEmpty(voucher));
    }

    [Theory]
    [InlineData("OD-AB12")]
    [InlineData("OD-AB12-CD34-EF56")]
    [InlineData("AB12-CD34")]
    [InlineData("OD-AB1!-CD34")]
    [InlineData("OD-AB12 CD34")]
    public void ValeForaDoFormatoFalha(string voucher)
    {
        Assert.False(VoucherFormat.IsValidOrEmpty(voucher));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValeVazioEValidoPorqueNaoEPrecisoDurantePromocao(string? voucher)
    {
        Assert.True(VoucherFormat.IsValidOrEmpty(voucher));
    }

    // ---------- deteção da box Android TV ----------

    private static DeviceReport Android()
    {
        var report = new DeviceReport { Platform = "android" };
        report.Device.Brand = "nokia";
        report.Device.Model = "box";
        return report;
    }

    [Fact]
    public void SemRelatorioFicaIndeterminado()
    {
        Assert.Equal(TvBoxVerdict.Unknown, TvBoxDetection.Evaluate(null));
    }

    [Fact]
    public void IosNuncaEBox()
    {
        var report = new DeviceReport { Platform = "ios" };
        Assert.Equal(TvBoxVerdict.NotBox, TvBoxDetection.Evaluate(report));
    }

    [Fact]
    public void AndroidComBateriaMedidaNaoEBox()
    {
        var report = Android();
        report.Set("battery.level", "info", "84%");
        Assert.Equal(TvBoxVerdict.NotBox, TvBoxDetection.Evaluate(report));
    }

    [Fact]
    public void AndroidSemBateriaExpostaEBoxProvavel()
    {
        var report = Android();
        report.Set("battery.present", "skipped", "sem bateria exposta");
        Assert.Equal(TvBoxVerdict.Box, TvBoxDetection.Evaluate(report));
    }

    [Fact]
    public void AndroidSemSinalNenhumFicaIndeterminado()
    {
        var report = Android();
        Assert.Equal(TvBoxVerdict.Unknown, TvBoxDetection.Evaluate(report));
    }

    [Fact]
    public void PacoteDoLauncherEODocumentado()
    {
        // O applicationId é parte do contrato com a fase de instalação.
        Assert.Equal("pt.oficinaos.tvlauncher", TvBoxDetection.LauncherPackage);
    }

    // ---------- plano do ecrã Instalar ----------

    [Fact]
    public void SemAparelhoPedeParaLigar()
    {
        var plan = InstallPlanner.Build(null);
        Assert.Equal(CorujaCompatibility.NoDevice, plan.Compatibility);
        Assert.Equal(TvBoxVerdict.Unknown, plan.TvBox);
    }

    [Fact]
    public void AndroidComVersaoECompativel()
    {
        var report = Android();
        report.Device.MarketingName = "Galaxy A15";
        report.Device.OsVersion = "14";
        var plan = InstallPlanner.Build(report);
        Assert.Equal(CorujaCompatibility.Compatible, plan.Compatibility);
        Assert.Equal("Galaxy A15", plan.DeviceName);
        Assert.Equal("14", plan.AndroidVersion);
    }

    [Fact]
    public void IosNaoECompativelComCoruja()
    {
        var report = new DeviceReport { Platform = "ios" };
        var plan = InstallPlanner.Build(report);
        Assert.Equal(CorujaCompatibility.NotAndroid, plan.Compatibility);
    }

    [Fact]
    public void AndroidSemVersaoLidaNaoPrometeCompatibilidade()
    {
        var report = Android();
        var plan = InstallPlanner.Build(report);
        Assert.Equal(CorujaCompatibility.UnknownVersion, plan.Compatibility);
    }

    // ---------- instalador pendente (DG-6) ----------

    [Fact]
    public async Task InstaladorPendenteNaoTocaNoAparelhoEDizDisponivelEmBreve()
    {
        var result = await new PendingCorujaInstaller().InstallAsync(null);
        Assert.False(result.Ok);
        Assert.Equal("install.unavailable", result.MessageKey);
    }
}
