using Xunit;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag.Tests;

public class ScanProgressPresenterTests
{
    [Fact]
    public void NomeDescobertoDuranteALeituraMantemAReferenciaParcial()
    {
        var presenter = new ScanProgressPresenter("Android", ["identity"], false, deviceId: "TESTDEVICE1729");
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("Android …1729", presenter.Start(now).DeviceName);
        var snapshot = presenter.Report(new AndroidScanProgress("identity", 1, 1,
            AndroidScanStepEvent.Updated, DeviceName: "Samsung Galaxy S21"), now);
        Assert.Equal("Samsung Galaxy S21 …1729", snapshot.DeviceName);
        Assert.Equal(snapshot.DeviceName, presenter.Finish(now).DeviceName);
    }

    [Theory]
    [InlineData(false, "ux6.logs")]
    [InlineData(true, "scan.step.logs")]
    public void RotuloDosRegistosRespeitaTerminologiaDoPerfil(bool tecnico, string chave)
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Telemóvel", steps, withBugreport: true, technicalTerms: tecnico);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        var snapshot = presenter.Report(new AndroidScanProgress("logs", 1, steps.Count), now);

        var logs = snapshot.Steps.Single(s => s.StepId == "logs");
        Assert.Equal(chave, logs.LabelKey);
        Assert.Equal(ScanStepVisualState.Running, logs.State);
        var bugreport = snapshot.Steps.Single(s => s.StepId == "bugreport");
        Assert.Equal(tecnico ? "scan.step.bugreport" : "scan.step.bugreport.simple", bugreport.LabelKey);
        Assert.Equal(ScanStepVisualState.Pending, bugreport.State);
        Assert.Equal("logs", snapshot.CurrentStepId);
    }

    [Fact]
    public void PassoSimuladoDeTresMinutosAvancaSemFicarMudo()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var t0 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        presenter.Start(t0);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), t0);

        var stillWorkingAt = (TimeSpan?)null;
        var lastElapsed = TimeSpan.Zero;
        for (var second = 1; second <= 180; second++)
        {
            var snapshot = presenter.Tick(t0.AddSeconds(second));
            Assert.True(snapshot.Elapsed > lastElapsed,
                "o relógio visível tem de continuar a mexer enquanto o passo decorre");
            lastElapsed = snapshot.Elapsed;
            if (snapshot.StillWorking && stillWorkingAt is null)
                stillWorkingAt = snapshot.Elapsed;
        }

        Assert.NotNull(stillWorkingAt);
        Assert.True(stillWorkingAt.Value <= TimeSpan.FromSeconds(20),
            $"o sinal «ainda a trabalhar» apareceu tarde demais: {stillWorkingAt}");
        var end = presenter.Tick(t0.AddMinutes(3));
        Assert.Equal("still", end.SubphaseKey);
        Assert.Equal("bugreport", end.CurrentStepId);
    }

    [Fact]
    public void ListaDePassosMostraFeitoACorrerEPorFazer()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: true, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("identity", 1, steps.Count), now);
        var snapshot = presenter.Report(new AndroidScanProgress("security", 2, steps.Count), now.AddSeconds(2));

        Assert.Equal(ScanStepVisualState.Done, snapshot.Steps.Single(s => s.StepId == "identity").State);
        Assert.Equal(ScanStepVisualState.Running, snapshot.Steps.Single(s => s.StepId == "security").State);
        Assert.Equal(ScanStepVisualState.Pending, snapshot.Steps.Single(s => s.StepId == "battery").State);
    }

    [Fact]
    public void ProgressoDoBugreportExpoeBytesESubfase()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        var snapshot = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Updated, "receiving", 5 * 1024 * 1024, 24 * 1024 * 1024), now);

        Assert.Equal("receiving", snapshot.SubphaseKey);
        Assert.Equal(5 * 1024 * 1024, snapshot.BytesReceived);
        Assert.Equal(24 * 1024 * 1024, snapshot.BytesEstimated);
    }





    [Fact]
    public void PercentagemAvancaDuranteOBugreportComBytesReais()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        var total = steps.Count;
        for (var i = 0; i < total - 1; i++)
            presenter.Report(new AndroidScanProgress(steps[i], i + 1, total), now);
        var basePercent = (total - 1) * 100.0 / total;

        var primeiro = presenter.Report(new AndroidScanProgress("bugreport", total, total,
            AndroidScanStepEvent.Updated, "receiving", 6L * 1024 * 1024, 24L * 1024 * 1024), now);
        var segundo = presenter.Report(new AndroidScanProgress("bugreport", total, total,
            AndroidScanStepEvent.Updated, "receiving", 12L * 1024 * 1024, 24L * 1024 * 1024),
            now.AddSeconds(3));

        Assert.NotNull(primeiro.Percent);
        Assert.True(primeiro.Percent.Value > basePercent,
            $"bytes reais têm de fazer a percentagem sair do patamar {basePercent:0.#}: {primeiro.Percent}");
        Assert.True(segundo.Percent!.Value > primeiro.Percent.Value,
            $"mais bytes têm de avançar a barra: {primeiro.Percent} → {segundo.Percent}");
    }

    [Fact]
    public void PercentagemSemMedicaoRealEIndeterminada()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);

        var identidade = presenter.Report(new AndroidScanProgress("identity", 1, steps.Count), now);
        var pedido = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Updated, "requesting"), now.AddSeconds(2));

        Assert.Null(identidade.Percent);
        Assert.Null(pedido.Percent);
        Assert.Equal(0d, identidade.ProgressBarValue);
        Assert.Equal(100d / steps.Count, pedido.ProgressBarValue);
        Assert.Equal(1, pedido.CompletedSteps);
        Assert.Equal(steps.ToList().IndexOf("bugreport") + 1, pedido.CurrentStepNumber);
    }

    [Fact]
    public void EstimativaDeTempoTerminaQuandoPrazoEUltrapassado()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Telemóvel", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("identity", 1, steps.Count), now);
        Assert.NotNull(presenter.Tick(now.AddSeconds(10)).Remaining);
        var late = presenter.Tick(now + presenter.EstimatedTotal);
        Assert.True(late.ExceededEstimate);
        Assert.Null(late.Remaining);
    }

    [Fact]
    public void PollingRepetidoSemNovidadeNaoEscondeOAindaATrabalhar()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var t0 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        presenter.Start(t0);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Updated, "receiving", 1024, 24 * 1024 * 1024), t0);

        for (var second = 1; second <= 21; second++)
        {
            // O ficheiro não cresce e a subfase não muda: isto é só sinal de
            // vida do processo, não novidade para o operador.
            presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
                AndroidScanStepEvent.Updated, "receiving", 1024, 24 * 1024 * 1024), t0.AddSeconds(second));
        }

        var snapshot = presenter.Tick(t0.AddSeconds(21));
        Assert.True(snapshot.StillWorking);
        Assert.Equal("still", snapshot.SubphaseKey);
    }

    [Fact]
    public void FinishMarcaOUltimoPassoComoFeito()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), now);

        var done = presenter.Finish(now.AddSeconds(90));

        Assert.Equal(ScanStepVisualState.Done, done.Steps.Single(s => s.StepId == "bugreport").State);
        Assert.Null(done.CurrentStepId);
    }

    [Fact]
    public void FinishDepoisDeFalhaNaoConverteErroEmFeito()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Failed, Error: "read-failed"), now.AddSeconds(1));

        var finished = presenter.Finish(now.AddSeconds(2));

        Assert.Equal(ScanStepVisualState.Error,
            finished.Steps.Single(s => s.StepId == "bugreport").State);
        Assert.Null(finished.Error);
    }

    [Fact]
    public void NovaTentativaDepoisDeErroLimpaOEStadoDeErro()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Updated, "receiving", 8L * 1024 * 1024, 24L * 1024 * 1024), now);
        var failed = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Failed, Error: "timeout"), now.AddSeconds(1));
        Assert.Equal(ScanStepVisualState.Error, failed.Steps.Single(s => s.StepId == "bugreport").State);

        var retried = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Updated, "requesting"), now.AddSeconds(2));

        Assert.Null(retried.Error);
        Assert.Equal(ScanStepVisualState.Running, retried.Steps.Single(s => s.StepId == "bugreport").State);
        Assert.Null(retried.BytesReceived);
        Assert.Null(retried.Percent);
    }

    [Fact]
    public void SaltarDepoisDeErroFechaOPassoELimpaOCartao()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Failed, Error: "timeout"), now.AddSeconds(1));

        var skipped = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Skipped), now.AddSeconds(2));

        Assert.Null(skipped.Error);
        Assert.Equal(ScanStepVisualState.Skipped,
            skipped.Steps.Single(s => s.StepId == "bugreport").State);
    }

    [Fact]
    public void BugreportTemEtiquetaSimplesForaDoPerfilTecnico()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var simples = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var tecnico = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true,
            technicalTerms: true);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal("scan.step.bugreport.simple",
            simples.Start(now).Steps.Single(s => s.StepId == "bugreport").LabelKey);
        Assert.Equal("scan.step.bugreport",
            tecnico.Start(now).Steps.Single(s => s.StepId == "bugreport").LabelKey);
    }

    [Fact]
    public void PassoSaltadoNaoContaComoFeitoEMantemSequencia()
    {
        var steps = AndroidCollector.PlanSteps(securityAudit: false, bugreportConsent: true);
        var presenter = new ScanProgressPresenter("Samsung Galaxy A10", steps, withBugreport: true);
        var now = DateTimeOffset.UtcNow;
        presenter.Start(now);
        presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count), now);
        var skipped = presenter.Report(new AndroidScanProgress("bugreport", steps.Count, steps.Count,
            AndroidScanStepEvent.Skipped), now.AddSeconds(3));

        Assert.Equal(ScanStepVisualState.Skipped, skipped.Steps.Single(s => s.StepId == "bugreport").State);
        Assert.NotEqual(100, skipped.Percent);
    }
}
