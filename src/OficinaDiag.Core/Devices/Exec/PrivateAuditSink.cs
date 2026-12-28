namespace OficinaDiag.Devices.Exec;

/// <summary>
/// O registo local do serviço de espionagem: fica o que se fez, mas não a que aplicação.
/// Quem abrir este computador mais tarde não pode ficar a saber o que ela tinha no telemóvel.
/// </summary>
public sealed class PrivateAuditSink(IDeviceAuditSink inner) : IDeviceAuditSink
{
    public void Write(DeviceAuditEntry entry) => inner.Write(entry with
    {
        Arguments = Hide(entry.Arguments),
        Undo = entry.Undo is { } undo ? undo with { Arguments = Hide(undo.Arguments) } : null,
    });

    private static Dictionary<string, string?> Hide(IReadOnlyDictionary<string, string?> arguments) =>
        arguments.ToDictionary(a => a.Key, a => a.Key == "package" ? "app do serviço" : a.Value);
}
