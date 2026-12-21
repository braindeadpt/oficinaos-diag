namespace OficinaDiag.Devices;

/// <summary>O que aconteceu ao passo neste evento de progresso.</summary>
public enum AndroidScanStepEvent
{
    /// <summary>O passo arrancou — o anterior, se ainda estava a decorrer, terminou.</summary>
    Started,
    /// <summary>O passo continua a decorrer e tem detalhe novo (subfase/bytes).</summary>
    Updated,
    /// <summary>O operador saltou este passo; a recolha segue para o próximo.</summary>
    Skipped,
    /// <summary>O passo falhou e está à espera da decisão do operador.</summary>
    Failed,
}

/// <summary>
/// Progresso visível do scan Android. Os três primeiros campos mantêm a forma
/// original; os restantes são opcionais para não obrigar passos simples a
/// inventar subfases ou bytes.
/// </summary>
public sealed record AndroidScanProgress(
    string StepId,
    int StepNumber,
    int TotalSteps,
    AndroidScanStepEvent Event = AndroidScanStepEvent.Started,
    string? Subphase = null,
    long? BytesReceived = null,
    long? BytesEstimated = null,
    string? Error = null,
    string? DeviceName = null);

/// <summary>Decisão do operador quando um passo recuperável falha.</summary>
public enum AndroidScanFailureDecision
{
    Retry,
    Skip,
}

/// <summary>Falha recuperável de um passo — o texto simples é da camada de UI.</summary>
public sealed record AndroidScanStepFailure(string StepId, string Error);

/// <summary>
/// Ponto de decisão da UI para falhas recuperáveis do scan. O coletor corre
/// fora da thread visual; a implementação WPF faz o marshal para o dispatcher.
/// </summary>
public interface IAndroidScanFailureHandler
{
    Task<AndroidScanFailureDecision> ResolveAsync(
        AndroidScanStepFailure failure,
        CancellationToken cancellationToken);
}

/// <summary>
/// Controlo operador→scan. Hoje só transporta «saltar este passo», mas fica
/// separado do progresso porque o progresso anda no sentido contrário.
/// </summary>
public sealed class AndroidScanControl
{
    private readonly object _gate = new();
    private CancellationTokenSource? _currentStep;

    /// <summary>Cancela apenas o passo em curso. Fora de um passo é um no-op.</summary>
    public void SkipCurrentStep()
    {
        CancellationTokenSource? step;
        lock (_gate) step = _currentStep;
        try { step?.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal StepScope OpenStep(CancellationToken scanToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(scanToken);
        lock (_gate)
        {
            // Defesa contra reentrância: um passo antigo nunca fica a comer
            // cancelamentos do passo novo.
            _currentStep?.Dispose();
            _currentStep = cts;
        }
        return new StepScope(this, cts);
    }

    private void CloseStep(CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_currentStep, cts)) _currentStep = null;
        }
        cts.Dispose();
    }

    internal sealed class StepScope : IDisposable
    {
        private readonly AndroidScanControl _owner;
        private readonly CancellationTokenSource _cts;
        private bool _disposed;

        internal StepScope(AndroidScanControl owner, CancellationTokenSource cts)
        {
            _owner = owner;
            _cts = cts;
        }

        public CancellationToken Token => _cts.Token;

        /// <summary>O token do passo cancelou sem o scan inteiro ter cancelado.</summary>
        public bool SkipRequested => _cts.IsCancellationRequested;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.CloseStep(_cts);
        }
    }
}
