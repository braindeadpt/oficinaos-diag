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
        report.Set("battery.present", "unavailable", "sem bateria exposta");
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
        report.Device.Brand = "samsung";
        report.Device.MarketingName = "Galaxy A15";
        report.Device.OsVersion = "14";
        var plan = InstallPlanner.Build(report);
        Assert.Equal(CorujaCompatibility.Compatible, plan.Compatibility);
        Assert.Equal("Samsung Galaxy A15", plan.DeviceName);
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

    // ---------- compatibilidade pelo nível de API (revisão DG-UX4) ----------

    [Fact]
    public void Sdk27EhDemasiadoVelhoParaACoruja()
    {
        var report = Android();
        report.Device.OsVersion = "8.1.0";
        report.Set("os.version", "info", "Android 8.1.0", "SDK 27, patch 2018-08-05");
        Assert.Equal(CorujaCompatibility.TooOld, InstallPlanner.Build(report).Compatibility);
    }

    [Fact]
    public void Sdk28EhOMinimoCompativel()
    {
        var report = Android();
        report.Device.OsVersion = "9";
        report.Set("os.version", "info", "Android 9", "SDK 28, patch 2019-01-05");
        Assert.Equal(CorujaCompatibility.Compatible, InstallPlanner.Build(report).Compatibility);
    }

    [Fact]
    public void Versao8SemSdkLidoEhDemasiadoVelha()
    {
        // Sem nível de API no detalhe, o número principal do texto decide.
        var report = Android();
        report.Device.OsVersion = "8.1.0";
        Assert.Equal(CorujaCompatibility.TooOld, InstallPlanner.Build(report).Compatibility);
    }

    [Fact]
    public void Versao9SemSdkLidoJaServe()
    {
        var report = Android();
        report.Device.OsVersion = "9";
        Assert.Equal(CorujaCompatibility.Compatible, InstallPlanner.Build(report).Compatibility);
    }

    [Fact]
    public void BoxAndroidTvNaoEParaACoruja()
    {
        // Box com Android novo: a Coruja é para telemóveis, aponta-se a TV Bela.
        var report = Android();
        report.Device.OsVersion = "12";
        report.Set("battery.present", "unavailable", "sem bateria exposta");
        var plan = InstallPlanner.Build(report);
        Assert.Equal(TvBoxVerdict.Box, plan.TvBox);
        Assert.Equal(CorujaCompatibility.TvBox, plan.Compatibility);
    }

    [Fact]
    public void PassoDaSegurancaSaltado_NaoContaComoSemCoruja()
    {
        var report = Android();
        Assert.True(InstallPlanner.OwnerUnread(report));
        report.Set("security.mdm", "skipped", "não lido");
        Assert.True(InstallPlanner.OwnerUnread(report));
        report.Set("security.mdm", "pass", "sem gestão remota");
        Assert.False(InstallPlanner.OwnerUnread(report));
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
