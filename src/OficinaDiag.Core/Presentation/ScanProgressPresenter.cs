using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

public enum ScanStepVisualState
{
    Pending,
    Running,
    Done,
    Skipped,
    Error,
}

/// <summary>Uma linha da lista de passos mostrada durante a leitura.</summary>
public sealed record ScanProgressStep(
    string StepId,
    string LabelKey,
    ScanStepVisualState State);

/// <summary>Estado completo e imutável que a UI pinta durante o scan.</summary>
public sealed record ScanProgressSnapshot(
    string DeviceName,
    IReadOnlyList<ScanProgressStep> Steps,
    string? CurrentStepId,
    string? SubphaseKey,
    long? BytesReceived,
    long? BytesEstimated,
    TimeSpan Elapsed,
    TimeSpan EstimatedTotal,
    bool StillWorking,
    bool ExceededEstimate,
    string? Error,
    double? Percent)
{
    public int CompletedSteps => Steps.Count(s => s.State is ScanStepVisualState.Done or ScanStepVisualState.Skipped);
    // A barra tem um patamar por passo, mesmo quando não há percentagem medida pelo aparelho.
    public double ProgressBarValue => Percent ?? (Steps.Count == 0 ? 0 : CompletedSteps * 100d / Steps.Count);
    public int CurrentStepNumber
    {
        get
        {
            for (var i = 0; i < Steps.Count; i++)
                if (Steps[i].StepId == CurrentStepId) return i + 1;
            return Math.Min(CompletedSteps + 1, Steps.Count);
        }
    }
    public TimeSpan? Remaining => Error is null && CurrentStepId is not null && Elapsed < EstimatedTotal
        ? EstimatedTotal - Elapsed : null;
}

/// <summary>
/// Transforma eventos finos do coletor no estado estável do ecrã. O relógio é
/// injectável: um passo simulado de três minutos prova o «ainda a trabalhar»
/// sem tornar a suite lenta.
/// </summary>
public sealed class ScanProgressPresenter
{
    public static readonly TimeSpan SilenceBeforeStillWorking = TimeSpan.FromSeconds(20);

    private readonly List<string> _steps;
    private readonly HashSet<string> _terminal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScanStepVisualState> _terminalStates = new(StringComparer.Ordinal);
    private string _deviceName;
    private readonly string? _deviceId;
    private readonly bool _withBugreport;
    private readonly bool _technicalTerms;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _lastEventAt;
    private string? _current;
    private string? _subphase;
    private long? _bytesReceived;
    private long? _bytesEstimated;
    private string? _error;
    private bool _started;

    public ScanProgressPresenter(string deviceName, IEnumerable<string> steps, bool withBugreport,
        bool technicalTerms = false, string? deviceId = null)
    {
        _deviceName = deviceName;
        _deviceId = deviceId;
        _steps = steps.ToList();
        _withBugreport = withBugreport;
        _technicalTerms = technicalTerms;
    }

    /// <summary>Estimativa honesta de ordem de grandeza — não uma promessa ao segundo.</summary>
    public TimeSpan EstimatedTotal => _withBugreport
        ? TimeSpan.FromMinutes(3.5)
        : TimeSpan.FromMinutes(1.25);

    public ScanProgressSnapshot Start(DateTimeOffset now)
    {
        _started = true;
        _startedAt = now;
        _lastEventAt = now;
        return Snapshot(now);
    }

    public ScanProgressSnapshot Report(AndroidScanProgress progress, DateTimeOffset now)
    {
        if (!_started) Start(now);
        // O polling do zip corre mesmo quando o tamanho não muda (o adb só
        // materializa alguns zips no fim). Um evento repetido não é novidade:
        // se nada mudou há 20 s, o operador tem de ver «ainda a trabalhar».
        var novidade = progress.Event is not AndroidScanStepEvent.Updated
            || (progress.Subphase is not null && progress.Subphase != _subphase)
            || (progress.BytesReceived is not null && progress.BytesReceived != _bytesReceived)
            || (progress.BytesEstimated is not null && progress.BytesEstimated != _bytesEstimated)
            || (!string.IsNullOrWhiteSpace(progress.DeviceName) && progress.DeviceName != _deviceName);
        if (novidade) _lastEventAt = now;
        if (!string.IsNullOrWhiteSpace(progress.DeviceName)) _deviceName = progress.DeviceName;
        if (progress.Event is AndroidScanStepEvent.Started or AndroidScanStepEvent.Updated
            or AndroidScanStepEvent.Failed)
        {
            if (_current is not null && _current != progress.StepId && !_terminal.Contains(_current))
                Close(_current, ScanStepVisualState.Done);
            _current = progress.StepId;
        }

        switch (progress.Event)
        {
            case AndroidScanStepEvent.Started:
                _subphase = progress.Subphase;
                _bytesReceived = progress.BytesReceived;
                _bytesEstimated = progress.BytesEstimated;
                _error = null;
                break;
            case AndroidScanStepEvent.Updated:
                _subphase = progress.Subphase ?? _subphase;
                // Null também é informação: na nova tentativa o zip ainda não
                // existe. Preservar os bytes da tentativa anterior fazia a
                // barra recomeçar a meio sem prova nenhuma.
                _bytesReceived = progress.BytesReceived;
                _bytesEstimated = progress.BytesEstimated;
                // Uma nova tentativa começa com updates da subfase, sem novo
                // Started — o cartão de erro tem de sair quando o trabalho retoma.
                _error = null;
                break;
            case AndroidScanStepEvent.Skipped:
                Close(progress.StepId, ScanStepVisualState.Skipped);
                if (_current == progress.StepId) _current = null;
                // O salto é a decisão final sobre o erro — o cartão não pode
                // continuar pendurado no ecrã depois de o passo fechar.
                _error = null;
                _subphase = null;
                _bytesReceived = null;
                _bytesEstimated = null;
                break;
            case AndroidScanStepEvent.Failed:
                _error = progress.Error ?? "unknown";
                _subphase = null;
                break;
        }
        return Snapshot(now);
    }

    /// <summary>Tique do relógio visual — avança o tempo e o sinal de vida.</summary>
    public ScanProgressSnapshot Tick(DateTimeOffset now) => Snapshot(now);

    public ScanProgressSnapshot Finish(DateTimeOffset now)
    {
        if (_current is not null && !_terminal.Contains(_current))
            Close(_current, _error is null ? ScanStepVisualState.Done : ScanStepVisualState.Error);
        _current = null;
        _subphase = null;
        _error = null;
        return Snapshot(now);
    }

    private void Close(string step, ScanStepVisualState state)
    {
        _terminal.Add(step);
        _terminalStates[step] = state;
    }

    private ScanProgressSnapshot Snapshot(DateTimeOffset now)
    {
        var rows = new List<ScanProgressStep>(_steps.Count);
        foreach (var step in _steps)
        {
            var state = _terminalStates.TryGetValue(step, out var terminal)
                ? terminal
                : step == _current
                    ? _error is null ? ScanStepVisualState.Running : ScanStepVisualState.Error
                    : ScanStepVisualState.Pending;
            var labelKey = (step, _technicalTerms) switch
            {
                ("bugreport", false) => "scan.step.bugreport.simple",
                ("logs", false) => "ux6.logs",
                _ => $"scan.step.{step}",
            };
            rows.Add(new ScanProgressStep(step, labelKey, state));
        }
        var elapsed = _started ? now - _startedAt : TimeSpan.Zero;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var silent = _current is not null && now - _lastEventAt >= SilenceBeforeStillWorking;
        var exceeded = _current is not null && elapsed >= EstimatedTotal;
        var completedCount = rows.Count(r => r.State is ScanStepVisualState.Done or ScanStepVisualState.Skipped);
        // Sem medição, não apresentar uma percentagem numérica do passo em curso.
        double? percent = null;
        if (_steps.Count > 0 && _current is null)
            percent = completedCount * 100.0 / _steps.Count;
        else if (_steps.Count > 0 && _error is null
            && _bytesReceived is { } received && _bytesEstimated is { } estimated && estimated > 0)
        {
            var fraction = Math.Clamp(received / (double)estimated, 0, 0.98);
            percent = (completedCount + fraction) * 100.0 / _steps.Count;
        }
        return new ScanProgressSnapshot(
            _deviceId is null ? _deviceName : DeviceCaption.Label(_deviceName, _deviceId),
            rows,
            _current,
            _error is null && silent ? "still" : _subphase,
            _bytesReceived,
            _bytesEstimated,
            elapsed,
            EstimatedTotal,
            silent,
            exceeded,
            _error,
            percent);
    }
}
