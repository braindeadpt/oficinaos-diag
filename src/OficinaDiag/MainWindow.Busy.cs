using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;

namespace OficinaDiag;

public partial class MainWindow
{
    private CancellationTokenSource? _opCts;
    private AndroidScanProgress? _scanProgress;
    private ScanProgressPresenter? _scanProgressPresenter;
    private AndroidScanControl? _scanControl;
    private readonly object _scanFailureDecisionGate = new();
    private TaskCompletionSource<AndroidScanFailureDecision>? _scanFailureDecision;
    private bool _scanReadingActive;
    private DateTimeOffset _scanProgressStarted;
    private DispatcherTimer? _scanProgressTimer;
    // Identidade da operação em curso: os eventos de Progress<T> chegam por
    // dispatcher e podem atrasar-se — sem ela, o progresso de um scan morto
    // pintava o rodapé do scan seguinte (e, ao ressuscitar _scanProgress,
    // impedia o relógio de reiniciar).
    private int _scanProgressGeneration;

    private void BeginBusy(string text, bool cancellable)
    {
        _busy = true;
        _opCts = new CancellationTokenSource();
        BusyText.Text = text;
        BusyProgress.IsIndeterminate = true;
        BusyProgress.Value = 0;
        BusyCancelButton.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        BusyCancelButton.IsEnabled = true;
        // O Início já tem o cartão/rodapé de operação do redesenho. Nos outros
        // ecrãs — sobretudo Estado → «Repetir diagnóstico» — a barra partilhada
        // é a única prova de vida; sem ela um bugreport consentido parecia
        // congelar a janela durante minutos.
        var homeHandlesOperation = RedesignShell.Visibility == Visibility.Visible
            && HomeScreen.Visibility == Visibility.Visible;
        BusyBar.Visibility = homeHandlesOperation ? Visibility.Collapsed : Visibility.Visible;
        HomeScreen.SetOperation(true, text);
        Workspace.IsEnabled = HomeScreen.Visibility == Visibility.Visible;
        RedesignNav.IsEnabled = false;
        UpdateSessionBar();
        DeviceSelector.IsEnabled = false;

        foreach (var b in BusyBlockedButtons()) b.IsEnabled = false;
    }

    /// <summary>
    /// Fecho da janela durante um scan: cancela a operação e para o relógio.
    /// Sem isto o DispatcherTimer continuava a disparar depois de fechada e
    /// a referência do Tick mantinha a janela viva no GC.
    /// </summary>
    private void StopBusyOnClose()
    {
        _opCts?.Cancel();
        _scanProgressTimer?.Stop();
    }

    private void EndBusy()
    {
        if (!_busy) return;
        BusyBar.Visibility = Visibility.Collapsed;
        _scanProgress = null;
        _scanProgressPresenter = null;
        _scanControl = null;
        lock (_scanFailureDecisionGate)
        {
            _scanFailureDecision?.TrySetResult(AndroidScanFailureDecision.Skip);
            _scanFailureDecision = null;
        }
        _scanProgressStarted = default;
        _scanProgressTimer?.Stop();
        HomeScreen.HideScanProgress();
        HomeScreen.SetOperation(false, "");
        BusyText.Text = "";
        BusyCancelButton.Visibility = Visibility.Collapsed;
        _opCts?.Dispose();
        _opCts = null;
        _busy = false;
        Workspace.IsEnabled = true;
        RedesignNav.IsEnabled = true;
        DeviceSelector.IsEnabled = true;

        SelectDevice(_current, announce: false);
        ChecklistButton.IsEnabled = ServiceButton.IsEnabled = true;
        SyncReportButtons();
        if (_scanReadingActive)
        {
            _scanReadingActive = false;
            ShowRedesign();
        }
    }

    private void UpdateScanProgress(AndroidScanProgress progress)
    {
        // O Progress<T> entra por dispatcher e pode chegar depois do EndBusy —
        // um evento atrasado não ressuscita o rodapé de uma operação fechada.
        if (!_busy) return;
        if (_scanProgress is null) _scanProgressStarted = DateTimeOffset.UtcNow;
        _scanProgress = progress;
        if (_scanProgressPresenter is not null)
            HomeScreen.UpdateScanProgress(_scanProgressPresenter.Report(progress, DateTimeOffset.UtcNow));
        if (_scanProgressTimer is null)
        {
            _scanProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _scanProgressTimer.Tick += (_, _) => PaintScanProgress();
        }
        if (!_scanProgressTimer.IsEnabled) _scanProgressTimer.Start();
        PaintScanProgress();
    }

    private void PaintScanProgress()
    {
        if (_scanProgress is not { } progress) return;
        // Depois do cancelamento o texto «a cancelar…» é a única verdade útil —
        // o relógio do passo já não volta a escrever por cima.
        if (_opCts?.IsCancellationRequested == true) return;
        double? percent = null;
        if (_scanProgressPresenter is not null)
        {
            var snapshot = _scanProgressPresenter.Tick(DateTimeOffset.UtcNow);
            HomeScreen.UpdateScanProgress(snapshot);
            percent = snapshot.Percent;
        }
        var stepKey = progress.StepId == "bugreport" && _profile != UserProfile.Tecnico
            ? "scan.step.bugreport.simple"
            : $"scan.step.{progress.StepId}";
        var step = L10n.T(stepKey);
        var elapsed = DateTimeOffset.UtcNow - _scanProgressStarted;
        var clock = elapsed.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
        var text = L10n.F("busy.scan.step", progress.StepNumber, progress.TotalSteps, step, clock);
        if (_scanProgressPresenter is null)
        {
            // Scans sem presenter (hoje iOS) continuam com a régua grossa de
            // passos; no Android a regra é medida real ou indeterminado.
            percent = progress.TotalSteps == 0 ? 0 : (progress.StepNumber - 1) * 100.0 / progress.TotalSteps;
        }
        BusyText.Text = text;
        BusyProgress.IsIndeterminate = percent is null;
        BusyProgress.Value = percent ?? 0;
        HomeScreen.SetOperation(true, text, percent);
    }

    private void BusyCancel_Click(object sender, RoutedEventArgs e) => RequestCancel();

    /// <summary>
    /// Cancela a operação viva com reação imediata. O unwinding pode demorar
    /// segundos quando há limpeza do aparelho a correr no fim (ex.: o slot do
    /// bugreport) — sem feedback o operador clicava outra vez por achar que o
    /// clique não tinha sido ouvido.
    /// </summary>
    private void RequestCancel()
    {
        if (_opCts is not { IsCancellationRequested: false } cts) return;
        cts.Cancel();
        BusyCancelButton.IsEnabled = false;
        var cancelling = L10n.T("busy.cancelling");
        BusyText.Text = cancelling;
        HomeScreen.SetOperation(true, cancelling,
            BusyProgress.IsIndeterminate ? null : BusyProgress.Value);
        HomeScreen.MarkOperationCancelling();
    }

    private IEnumerable<Button> BusyBlockedButtons()
    {
        yield return ScanButton;
        yield return RescanButton;
        yield return TestButton;
        yield return BenchButton;
        yield return PerfButton;
        yield return MirrorButton;
        yield return AppsButton;
        yield return MaintenanceButton;
        yield return ChecklistButton;
        yield return ServiceButton;
        yield return CompareButton;
        yield return LabelButton;
        yield return ClientButton;
        yield return ExportButton;
        yield return SendButton;
        yield return AiButton;
        yield return MaintenanceAiButton;
        yield return InsuranceButton;
    }
}
