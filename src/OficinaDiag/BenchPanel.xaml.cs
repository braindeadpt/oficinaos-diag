using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Devices;

namespace OficinaDiag;

/// <summary>
/// SCAN+ — sessão guiada de potência (~60s), cabo de dados sempre ligado:
/// 1) base 15s → 2) carga de trabalho 20s (ecrã+brilho máximo — ΔV/ΔI →
/// resistência interna) → 3) recuperação 25s.
/// Em Android a carga é aplicada por ADB; em iOS é instrução manual.
/// </summary>
public sealed partial class BenchPanel : UserControl, IInteractiveSession
{
    private const int BaseSec = 15;
    private const int LoadSec = 20;
    private const int RecoverSec = 25;

    private readonly Func<Task<LiveTelemetry?>> _probe;
    private readonly Func<Task>? _loadOn;
    private readonly Func<Task>? _loadOff;
    /// <summary>Aviso de nova tentativa — o MainWindow repõe o contador de quedas USB.</summary>
    private readonly Action? _sessionStarted;
    /// <summary>Aviso de fim das medições — o MainWindow desarma o contador de quedas.</summary>
    private readonly Action? _sessionEnded;
    private CancellationTokenSource? _cts;
    // Sessão a decorrer: fechar a meio pede confirmação em vez de deitar
    // fora 60 s de medições com um clique no X.
    private bool _sessaoACorrer;

    /// <summary>Preenchido quando a sessão termina com dados suficientes.</summary>
    public PowerSessionResult? Result { get; private set; }

    public event EventHandler? CloseRequested;
    public bool SavedAndDone { get; private set; }

    public BenchPanel(string deviceLabel, Func<Task<LiveTelemetry?>> probe,
        Func<Task>? loadOn = null, Func<Task>? loadOff = null,
        Action? sessionStarted = null, Action? sessionEnded = null)
    {
        InitializeComponent();
        HeaderText.Text = L10n.T("bench.header");
        Instr.Text = L10n.T("bench.instr.idle");
        TempLegend.Text = L10n.T("bench.legend.temp");
        ScopeWaiting.Text = L10n.T("bench.scope.waiting");
        ResetPhases();
        StartBtn.Content = L10n.Btn("btn.start");
        DoneBtn.Content = L10n.Btn("btn.saveclose");
        CloseBtn.Content = L10n.Btn("btn.close");
        _probe = probe;
        _loadOn = loadOn;
        _loadOff = loadOff;
        _sessionStarted = sessionStarted;
        _sessionEnded = sessionEnded;
        DeviceLabel.Text = deviceLabel;
        Scope.Reset(BaseSec + LoadSec + RecoverSec);
    }

    private void ResetPhases()
    {
        Phase1.Text = L10n.T("bench.step.base");
        Phase2.Text = L10n.T("bench.step.load");
        Phase3.Text = L10n.T("bench.step.recover");
        SetPhase(0, 0);
    }

    private void SetPhase(int done, int current)
    {
        MarkPhase(Phase1, done >= 1 ? 2 : current == 1 ? 1 : 0);
        MarkPhase(Phase2, done >= 2 ? 2 : current == 2 ? 1 : 0);
        MarkPhase(Phase3, done >= 3 ? 2 : current == 3 ? 1 : 0);
    }

    private void MarkPhase(TextBlock tb, int state)
    {
        tb.Foreground = state switch
        {
            2 => (Brush)FindResource("SuccessTextBrush"),
            1 => (Brush)FindResource("WarnBrush"),
            _ => (Brush)FindResource("BodyDimBrush"),
        };
        tb.FontWeight = state == 1 ? FontWeights.Bold : FontWeights.Normal;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        StartBtn.IsEnabled = false;
        _sessaoACorrer = true;
        _cts = new CancellationTokenSource();
        // Uma sessão inconclusiva pode ser repetida — o osciloscópio
        // recomeça limpo em vez de sobrepor as amostras da tentativa morta.
        Scope.Reset(BaseSec + LoadSec + RecoverSec);
        Scope.Visibility = Visibility.Hidden;
        ScopeLegend.Visibility = Visibility.Collapsed;
        ScopeWaiting.Visibility = Visibility.Visible;
        Live.Text = L10n.T("bench.scope.waiting");
        // E as quedas USB contam-se por tentativa: as da tentativa anterior
        // não podem manchar uma repetição estável.
        _sessionStarted?.Invoke();
        var samples = new List<PowerSample>();
        var sw = Stopwatch.StartNew();
        var loadApplied = false;
        try
        {
            SetPhase(0, 1);
            Instr.Text = L10n.T("bench.phase1");
            await RunPhase(samples, 1, sw, sw.Elapsed + TimeSpan.FromSeconds(BaseSec));

            SetPhase(1, 2);
            Instr.Text = L10n.T(_loadOn is not null ? "bench.phase2.auto" : "bench.phase2.ios");
            if (_loadOn is not null) { await _loadOn(); loadApplied = true; }
            await RunPhase(samples, 2, sw, sw.Elapsed + TimeSpan.FromSeconds(LoadSec));

            SetPhase(2, 3);
            Instr.Text = L10n.T(_loadOff is not null ? "bench.phase3.auto" : "bench.phase3.ios");
            if (_loadOff is not null) { await _loadOff(); loadApplied = false; }
            await RunPhase(samples, 3, sw, sw.Elapsed + TimeSpan.FromSeconds(RecoverSec));

            SetPhase(3, 0);
            Instr.Text = L10n.T("bench.done");
            Result = PowerAnalyzer.Analyze(samples);
            if (Result.SampleCount == 0)
            {
                // Zero amostras = o telemóvel não expôs leitura nenhuma em
                // 60 s. Gravar daria «saúde 100/100» e grau A à custa de
                // verificações fabricadas — a sessão é inconclusiva e o
                // técnico repete a bancada (Start volta a ficar ativo).
                Verdict.Text = L10n.T("bench.inconclusive");
                StartBtn.IsEnabled = true;
            }
            else
            {
                Verdict.Text = Result.ChargeDetail +
                               (Result.InternalResistanceMohm is { } ir
                                   ? L10n.F("bench.verdict.ir", ir)
                                   : Result.VoltageSagMv is { } sag && sag > 0
                                       ? L10n.F("bench.verdict.sag", sag) : "");
                DoneBtn.IsEnabled = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Utilizador fechou a janela a meio da sessão: não é falha do
            // telefone, só repõe a carga que ficou aplicada e sai calado.
            if (loadApplied && _loadOff is not null)
                try { await _loadOff(); } catch { /* telefone pode ter saído */ }
        }
        catch (Exception ex)
        {
            // Abort a meio da fase 2 (janela fechada, probe morto) — repõe
            // o estado do telefone, senão o stay-on ficava ligado no aparelho
            // do cliente.
            if (loadApplied && _loadOff is not null)
                try { await _loadOff(); } catch { /* telefone pode ter saído */ }
            Verdict.Text = L10n.F("bench.aborted", ex.Message);
            if (samples.Count > 10)
            {
                Result = PowerAnalyzer.Analyze(samples);
                DoneBtn.IsEnabled = true;
            }
            else StartBtn.IsEnabled = true;
        }
        finally
        {
            _sessaoACorrer = false;
            // As medições acabaram — quedas a partir daqui (ex.: o técnico
            // a desligar o cabo para gravar) já não são do teste.
            _sessionEnded?.Invoke();
        }
        if (!string.IsNullOrEmpty(Verdict.Text)) VerdictCard.Visibility = Visibility.Visible;
    }

    private async Task RunPhase(List<PowerSample> samples, int phase, Stopwatch sw, TimeSpan end)
    {
        while (sw.Elapsed < end)
        {
            var t = await _probe();
            if (t is not null)
            {
                var s = new PowerSample(sw.Elapsed.TotalSeconds, phase,
                    t.Milliamps, t.Volts, t.TempC, t.Percent, t.Charging,
                    t.NegotiatedWatts, t.SocTempC);
                samples.Add(s);
                Scope.AddSample(s);
                Scope.Visibility = Visibility.Visible;
                ScopeLegend.Visibility = Visibility.Visible;
                ScopeWaiting.Visibility = Visibility.Collapsed;
                Live.Text = Format(t);
            }
            Elapsed.Text = L10n.F("bench.elapsed",
                (int)sw.Elapsed.TotalSeconds, (int)(end - sw.Elapsed).TotalSeconds);
            await Task.Delay(2000, _cts!.Token);
        }
    }

    private static string Format(LiveTelemetry t)
    {
        var parts = new List<string>();
        if (t.Milliamps is { } m)
            parts.Add(t.Charging switch
            {
                true => $"{m} mA {L10n.T("power.charging")}",
                false => $"{m} mA {L10n.T("power.discharging")}",
                _ => $"{m} mA",
            });
        if (t.Volts is { } v) parts.Add($"{v:0.00}V");
        if (t.TempC is { } c) parts.Add($"{c:0.#}°C");
        if (t.SocTempC is { } sc) parts.Add($"SoC {sc:0.#}°C");
        if (t.Percent is { } p) parts.Add($"batt {p}%");
        if (t.NegotiatedWatts is { } w) parts.Add($"neg {w:0}W");
        return parts.Count > 0 ? string.Join(", ", parts) : "";
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        SavedAndDone = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    /// <summary>
    /// O host pede o fecho. Com a sessão a correr confirma-se primeiro —
    /// 60 s de medições não se deitam fora com um clique no voltar.
    /// </summary>
    public bool SessionRunning => _sessaoACorrer;

    public void AbortForAppExit() => _cts?.Cancel();

    public void RequestClose()
    {
        if (_sessaoACorrer && MessageBox.Show(
                Application.Current.MainWindow, L10n.T("bench.confirm.abort"),
                L10n.T("bench.title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _cts?.Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

}
