using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag;

public partial class MainWindow
{
    private string? _interruptedScanId;
    private ScanRecoveryWatch? _activeScanRecovery;

    private void ClearScanRecovery() => _interruptedScanId = null;

    private bool TryShowScanRecovery(Action<string, string?, Action?> show)
    {
        if (_interruptedScanId is not { } id) return false;
        if (_current is not null && !DeviceIds.Same(_current.Id, id))
        {
            ClearScanRecovery();
            return false;
        }
        if (_current?.State != "ready")
        {
            show(L10n.T("connection.reconnect"), null, null);
            return true;
        }
        show(L10n.T("connection.retry"), L10n.T("scan.retry"), () =>
        {
            if (_interruptedScanId is { } pending && DeviceIds.Same(pending, id)
                && _current?.State == "ready" && DeviceIds.Same(_current.Id, id)
                && !_busy && ScanButton.IsEnabled)
                StartReading();
        });
        return true;
    }

    private ScanRecoveryWatch WatchScanRecovery(string id)
    {
        var watch = new ScanRecoveryWatch(this, id);
        _activeScanRecovery = watch;
        return watch;
    }

    // Chamado antes de SelectDevice cancelar a operação anterior.
    private void ObserveScanDeviceChange(DetectedDevice? next)
    {
        if (_activeScanRecovery is not { } watch || watch.Lost) return;
        if (!ScanRecoveryPolicy.IsDeviceLoss(watch.Id, next?.Id, next?.State == "ready",
                _opCts?.IsCancellationRequested == true)) return;
        watch.Lost = true;
        _interruptedScanId = watch.Id;
        // A revogação da depuração mantém o mesmo ID canónico. SelectDevice só
        // cancela ao trocar de aparelho e não pode deixar o coletor à espera.
        if (_scanConsentOpen) _scanConsentPanel?.CancelPanel();
        else if (next is not null && DeviceIds.Same(watch.Id, next.Id)) _opCts?.Cancel();
    }

    private sealed class ScanRecoveryWatch(MainWindow owner, string id) : IDisposable
    {
        public string Id { get; } = id;
        public bool Lost { get; set; }
        public void Dispose()
        {
            if (ReferenceEquals(owner._activeScanRecovery, this))
                owner._activeScanRecovery = null;
        }
    }
}
