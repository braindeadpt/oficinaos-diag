using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Comparação antes/agora do separador Entregar DG-UX3.</summary>
public sealed class DeliveryPlannerTests
{
    private static long _tick;
    private static DeviceReport Report() => new()
    {
        CollectedAt = DateTimeOffset.UnixEpoch.AddTicks(System.Threading.Interlocked.Increment(ref _tick)),
        Device = new DeviceIdentity { Serial = "test-device" }
    };

    [Fact]
    public void SemScanAnteriorTemEntregaveisMasSemComparacao()
    {
        var current = Report();

        var plan = DeliveryPlanner.Build(current, null);

        Assert.False(plan.HasPrevious);
        Assert.Null(plan.PreviousAt);
        Assert.Empty(plan.Rows);
    }

    [Theory]
    [InlineData("warn")]
    [InlineData("fail")]
    public void ProblemasAtuaisExigemRevisaoMesmoSemReferenciaValida(string status)
    {
        var other = Report();
        other.Device.Serial = "other-device";
        var current = Report();
        current.Set("test.touch", status, "zona sem resposta");
        Assert.True(DeliveryPlanner.Build(current, null).RequiresReview);
        var plan = DeliveryPlanner.Build(current, other);
        Assert.False(plan.HasPrevious);
        Assert.True(plan.RequiresReview);
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void EntregaRegistadaApareceMesmoSemScanAnterior()
    {
        var current = Report();
        current.Set("service.delivery", "info", "01-02-2026 15:30", "Aparelho entregue ao cliente");

        var plan = DeliveryPlanner.Build(current, null);

        Assert.True(plan.Delivered);
        Assert.Equal("01-02-2026 15:30", plan.DeliveredAt);
    }

    [Fact]
    public void ReparacaoDoEcraApareceComoMelhoriaConfirmada()
    {
        var before = Report();
        before.Set("checklist.screen_visual", "fail", "vidro rachado");
        var now = Report();
        now.Set("checklist.screen_visual", "pass", "sem danos");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.screen");
        Assert.Equal("vidro rachado", row.Before);
        Assert.Equal("sem danos", row.Now);
        Assert.True(row.Improved);
    }

    [Fact]
    public void FalhaNovaForaDaTabelaNaoDeixaAEntregaTodaVerde()
    {
        var before = Report();
        before.Set("test.touch", "fail", "sem resposta");
        var now = Report();
        now.Set("test.touch", "pass", "ok");
        Assert.False(DeliveryPlanner.Build(now, before).RequiresReview);

        now.Set("test.camera_back", "fail", "sem imagem");
        var plan = DeliveryPlanner.Build(now, before);
        Assert.True(plan.HasVerifiedImprovement);
        Assert.True(plan.RequiresReview);
    }

    [Fact]
    public void BateriaComMaisCiclosESaudeMelhoraNaComparacao()
    {
        var before = Report();
        before.Set("battery.capacity", "fail", "68%");
        var now = Report();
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
        var before = Report();
        before.Set("battery.temp", "warn", "43.5 °C");
        var now = Report();
        now.Set("battery.temp", "pass", "31.2 °C");

        var plan = DeliveryPlanner.Build(now, before);

        var row = Assert.Single(plan.Rows, r => r.LabelKey == "delivery.row.temperature");
        Assert.True(row.Improved);
    }

    [Fact]
    public void TestesPassamAContarPassadosNoScanAtual()
    {
        var before = Report();
        before.Set("test.touch", "fail", "falhou");
        var now = Report();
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
        var before = Report();
        before.Set("test.touch", "fail", "falha");
        var now = Report();
        now.Set("test.touch", status, status);
        var plan = DeliveryPlanner.Build(now, before);
        var row = Assert.Single(plan.Rows, r => r.TestKey == "test.touch");
        Assert.Equal(expected, row.Verdict);
        Assert.Equal(expected == DeliveryVerdict.Verified, plan.HasVerifiedImprovement);
        Assert.Equal(status is "pass" or "warn", row.Improved);
    }

    [Fact]
    public void OutroTesteAprovadoNaoConfirmaToque()
    {
        var before = Report();
        before.Set("test.touch", "fail", "falha");
        var now = Report();
        now.Set("test.screen", "pass", "imagem");
        var plan = DeliveryPlanner.Build(now, before);
        Assert.False(plan.HasVerifiedImprovement);
        Assert.Equal(DeliveryVerdict.RetestNeeded,
            Assert.Single(plan.Rows, r => r.TestKey == "test.touch").Verdict);
    }

    [Fact]
    public void AgravamentoNaoContaComoMelhoria()
    {
        var before = Report();
        before.Set("test.touch", "warn", "aviso");
        var now = Report();
        now.Set("test.touch", "fail", "falha");
        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "test.touch");
        Assert.Equal(DeliveryVerdict.Worsened, row.Verdict);
        Assert.False(row.Improved);
    }

    [Fact]
    public void TesteManualTransportadoPrecisaDeNovaMedicao()
    {
        var before = Report();
        before.Set("test.touch", "fail", "falha");
        var now = Report();
        now.PreserveManualFrom(before);
        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "test.touch");
        Assert.Equal(DeliveryVerdict.RetestNeeded, row.Verdict);
        Assert.False(row.Improved);
    }

    [Fact]
    public void ComparacaoTraduzEstadosDeBateriaESemLeituraNaoUsaTravessao()
    {
        var before = Report();
        before.Set("battery.health", "warn", "overheat");
        var now = Report();
        now.Set("battery.health", "pass", "good");

        var row = Assert.Single(DeliveryPlanner.Build(now, before).Rows, r => r.TestKey == "battery.health");

        Assert.Equal("Sobreaquecida", row.Before);
        Assert.Equal("Boa", row.Now);

        var semAgora = Report();
        var rowSemLeitura = Assert.Single(DeliveryPlanner.Build(semAgora, before).Rows,
            r => r.TestKey == "battery.health");
        Assert.Equal(L10n.T("delivery.noReading"), rowSemLeitura.Now);
        Assert.DoesNotContain("—", rowSemLeitura.Now);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("other-device")]
    public void SemSerialCorrespondenteNaoConfirmaReparacao(string? serial)
    {
        var before = Report();
        before.Device.Serial = serial;
        before.Set("test.touch", "fail", "falha");
        var now = Report();
        now.Set("test.touch", "pass", "ok");

        var plan = DeliveryPlanner.Build(now, before);

        Assert.False(plan.HasPrevious);
        Assert.False(plan.HasVerifiedImprovement);
        Assert.Empty(plan.Rows);
    }

    [Fact]
    public void LimpezaSemTestesNaoEscondeOAnteriorMesmoSeMarcadaComoReferencia()
    {
        var before = Report();
        before.Set("battery.temp", "warn", "41 °C");
        var cleanup = Report();
        cleanup.Maintenance = new OficinaDiag.Maintenance.MaintenanceReport();
        cleanup.Set("service.delivery", "info", "ontem");
        var now = Report();
        now.Set("battery.temp", "pass", "33 °C");
        var previous = DeliveryPlanner.PreviousReportFor(now, cleanup, [cleanup, now, before]);
        Assert.Same(before, previous);
        var plan = DeliveryPlanner.Build(now, previous);
        Assert.True(plan.HasVerifiedImprovement);
        Assert.Null(DeliveryPlanner.PreviousReportFor(now, null, [cleanup]));
    }

    [Fact]
    public void TesteDeToqueMaisRecenteTemOMesmoPesoQueALeituraDaBateria()
    {
        var battery = Report();
        battery.Set("battery.capacity", "pass", "94%");
        var touch = Report();
        touch.Set("test.touch", "fail", "sem resposta");
        var now = Report();
        now.Set("battery.capacity", "pass", "94%");
        now.Set("test.touch", "pass", "ok");
        var previous = DeliveryPlanner.PreviousReportFor(now, null, [touch, battery]);
        var plan = DeliveryPlanner.Build(now, previous);
        Assert.Equal(touch.CollectedAt, plan.PreviousAt);
        Assert.Equal(DeliveryVerdict.Verified, Assert.Single(plan.Rows, r => r.TestKey == "test.touch").Verdict);
        Assert.Equal(DeliveryVerdict.NoComparison, Assert.Single(plan.Rows, r => r.TestKey == "battery.capacity").Verdict);
        touch.Set("test.touch", "pass", "ok");
        Assert.Same(touch, DeliveryPlanner.PreviousReportFor(now, null, [battery, touch]));
    }

    [Fact]
    public void InspecaoIntermediaNaoSubstituiDiagnosticoComBateriaComparavel()
    {
        const string udid = "00008110-001234560123401E";
        var diagnosis = Report();
        diagnosis.Platform = "ios";
        diagnosis.Device.Serial = "APPLE123456";
        diagnosis.Set("battery.capacity", "fail", "68%");
        var inspection = Report();
        inspection.Platform = "ios";
        inspection.Device.Serial = udid;
        inspection.Set("checklist.screen_visual", "pass", "ok");
        var now = Report();
        now.Platform = "ios";
        now.Device.Serial = diagnosis.Device.Serial;
        now.IosConnectionId = udid;
        now.Set("battery.capacity", "pass", "100%");
        now.Set("checklist.screen_visual", "pass", "ok");
        var previous = DeliveryPlanner.PreviousReportFor(now, null, [inspection, diagnosis]);
        var plan = DeliveryPlanner.Build(now, previous);
        Assert.Equal(diagnosis.CollectedAt, plan.PreviousAt);
        var row = Assert.Single(plan.Rows, r => r.TestKey == "battery.capacity");
        Assert.Equal(DeliveryVerdict.Verified, row.Verdict);
        Assert.Contains("68%", row.Before);
        Assert.Contains("100%", row.Now);
        Assert.Same(inspection, DeliveryPlanner.PreviousReportFor(now, inspection, [diagnosis]));
    }

    [Fact]
    public void InspecaoPorUdidComparaComASerieAppleApenasNoMesmoIphone()
    {
        const string udid = "00008110-001234560123401E";
        var inspection = Report();
        inspection.Platform = "ios";
        inspection.Device.Serial = udid;
        inspection.Set("checklist.screen_visual", "fail", "rachado");
        var now = Report();
        now.Platform = "ios";
        now.Device.Serial = "APPLE123456";
        now.IosConnectionId = udid;
        now.PreserveManualFrom(inspection);
        var previous = DeliveryPlanner.PreviousReportFor(now, null, [inspection]);
        Assert.Same(inspection, previous);
        var plan = DeliveryPlanner.Build(now, previous);
        Assert.Equal(DeliveryVerdict.RetestNeeded, Assert.Single(plan.Rows, r => r.TestKey == "checklist.screen_visual").Verdict);
        Assert.Equal("APPLE123456", now.Device.Serial);
        Assert.DoesNotContain(udid, System.Text.Json.JsonSerializer.Serialize(now));
        now.IosConnectionId = "00008110-001234560123401F";
        Assert.Null(DeliveryPlanner.PreviousReportFor(now, inspection, [inspection]));
        now.IosConnectionId = udid;
        inspection.Platform = "android";
        Assert.False(DeliveryPlanner.Build(now, inspection).HasPrevious);
    }

    [Fact]
    public void AutorizacaoUsbMantemIdentidadeDoAparelho()
    {
        var before = Report();
        before.Device.Serial += "!";
        Assert.True(DeliveryPlanner.Build(Report(), before).HasPrevious);
    }

    [Fact]
    public void ScanIgualOuPosteriorNaoServeDeAntes()
    {
        var before = Report();
        var now = Report();
        before.CollectedAt = now.CollectedAt;
        Assert.False(DeliveryPlanner.Build(now, before).HasPrevious);
        before.CollectedAt = now.CollectedAt.AddDays(1);
        Assert.False(DeliveryPlanner.Build(now, before).HasPrevious);
    }

    [Fact]
    public void PlataformasDiferentesNaoComparamMasHistoricoSemPlataformaComparaPorSerial()
    {
        var before = Report();
        var now = Report();
        before.Platform = "ios";
        now.Platform = "android";
        now.Device.Serial = "TEST-DEVICE";
        Assert.False(DeliveryPlanner.Build(now, before).HasPrevious);
        before.Platform = "unknown";
        Assert.True(DeliveryPlanner.Build(now, before).HasPrevious);
    }

    [Theory]
    [InlineData("fail", "01-02-2026 15:30")]
    [InlineData("skipped", "01-02-2026 15:30")]
    [InlineData("info", null)]
    [InlineData("info", " ")]
    public void EventoIncompletoNaoMarcaEntregue(string status, string? value)
    {
        var now = Report();
        now.Set("service.delivery", status, value);
        var plan = DeliveryPlanner.Build(now, null);
        Assert.False(plan.Delivered);
        Assert.Null(plan.DeliveredAt);
    }
}
