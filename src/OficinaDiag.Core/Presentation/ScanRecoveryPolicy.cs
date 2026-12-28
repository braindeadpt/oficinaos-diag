using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

public static class ScanRecoveryPolicy
{
    public static bool IsDeviceLoss(string scanId, string? nextId, bool ready, bool cancellationRequested) =>
        !cancellationRequested && (!ready || nextId is null || !DeviceIds.Same(scanId, nextId));
}
