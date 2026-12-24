namespace OficinaDiag.Devices;

/// <summary>O que o computador ouve pelo cabo de um telemóvel que não dá sinal.</summary>
internal enum CableSignal
{
    /// <summary>O Windows não deixou ler as portas USB: não se conclui nada.</summary>
    Unreadable,
    /// <summary>Não apareceu nenhum aparelho.</summary>
    Silent,
    /// <summary>Já havia um aparelho USB a falhar antes de se ligar o telemóvel.</summary>
    FaultBefore,
    /// <summary>Apareceu um aparelho que não consegue identificar-se.</summary>
    Fault,
    /// <summary>Aparece e desaparece sozinho.</summary>
    Unstable,
    /// <summary>Está num modo de serviço.</summary>
    Mode,
    /// <summary>O sistema do telemóvel responde.</summary>
    Phone,
    /// <summary>Apareceu um aparelho USB que não parece um telemóvel.</summary>
    Other,
}

/// <param name="Mode">edl, brom, odin, dfu, iosrecovery ou fastboot, quando está num modo.</param>
/// <param name="Name">Nome que o Windows dá ao aparelho novo.</param>
internal sealed record CableHeard(CableSignal Signal, string? Mode = null, string? Name = null);

/// <summary>
/// Compara o que está ligado por USB com o que já lá estava antes de se ligar o
/// telemóvel. Só diz o que ouviu: a causa é sempre uma suspeita.
/// </summary>
internal sealed class CableListener
{
    internal const int DropsToWarn = 3;
    internal static readonly TimeSpan DropWindow = TimeSpan.FromSeconds(60);

    private HashSet<string>? _before;
    private readonly Queue<DateTimeOffset> _drops = new();
    private bool _present;

    /// <param name="now">null quando não se conseguiu ler.</param>
    /// <param name="detectedState">Estado que o adb, o fastboot ou as ferramentas do iPhone já deram.</param>
    internal CableHeard Observe(IReadOnlyList<UsbPresence>? now, string? detectedState, DateTimeOffset at)
    {
        if (detectedState == "fastboot") return new(CableSignal.Mode, "fastboot");
        if (now is null)
            return new(IsAlive(detectedState) ? CableSignal.Phone : CableSignal.Unreadable);

        var ids = now.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _before ??= ids;
        // O que saiu deixa de ser «de antes»: ao voltar a ligar, conta como novo.
        _before.IntersectWith(ids);
        var arrived = now.Where(d => !_before.Contains(d.Id)).ToList();
        CountDrop(arrived.Count > 0, at);

        foreach (var device in now)
            if (ServiceModeUsb.MatchServiceMode(device.Name, device.Id) is { } mode)
                return new(CableSignal.Mode, mode.State);
        if (_drops.Count >= DropsToWarn) return new(CableSignal.Unstable);
        if (IsAlive(detectedState) || now.Any(d => d.IsPhone)) return new(CableSignal.Phone);
        if (arrived.Any(d => d.Failed)) return new(CableSignal.Fault);
        if (arrived.FirstOrDefault() is { } other) return new(CableSignal.Other, Name: other.Name);
        return new(now.Any(d => d.Failed) ? CableSignal.FaultBefore : CableSignal.Silent);
    }

    /// <summary>«offline» não conta: o adb inventa entradas dessas sem telemóvel nenhum.</summary>
    private static bool IsAlive(string? state) => state is "ready" or "unauthorized" or "recovery" or "sideload";

    private void CountDrop(bool present, DateTimeOffset at)
    {
        if (_present && !present) _drops.Enqueue(at);
        _present = present;
        while (_drops.TryPeek(out var first) && at - first > DropWindow) _drops.Dequeue();
    }
}
