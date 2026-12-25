using System.Collections.ObjectModel;

namespace OficinaDiag.Devices.Exec;

/// <summary>Risco declarado pelo comando — distinto da confirmação no UI.</summary>
public enum DeviceRisk
{
    /// <summary>Só observa o dispositivo.</summary>
    Leitura = 0,

    /// <summary>Altera estado de forma reversível ou sem perda persistente esperada.</summary>
    Reversivel = 1,

    /// <summary>Pode remover dados ou alterar a administração do dispositivo.</summary>
    Destrutivo = 2,
}

/// <summary>Binário concreto que executa o comando.</summary>
public enum DeviceCommandTool
{
    Adb,
    Fastboot,
    IdeviceDiagnostics,
    IdeviceCrashReport,
    IdeviceInstaller,
}

/// <summary>
/// Comando tipado executável num dispositivo. Os argumentos do processo já
/// vêm separados; o alvo é representado por um marcador interno substituído
/// pelo serial/UDID validado no DeviceExec.
/// </summary>
public sealed record DeviceCommand
{
    private const string TargetMarker = "\u0001DEVICE_TARGET\u0001";

    internal DeviceCommand(
        string id,
        DeviceRisk risk,
        DeviceCommandTool tool,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?> auditArguments,
        bool requiresTarget = true,
        bool useUtf8Output = false)
    {
        Id = id;
        Risk = risk;
        Tool = tool;
        Arguments = new ReadOnlyCollection<string>(arguments.ToArray());
        AuditArguments = new ReadOnlyDictionary<string, string?>(
            new Dictionary<string, string?>(auditArguments, StringComparer.Ordinal));
        RequiresTarget = requiresTarget;
        UseUtf8Output = useUtf8Output;
    }

    /// <summary>Nome estável usado no audit log e nos testes.</summary>
    public string Id { get; }

    public DeviceRisk Risk { get; }

    public DeviceCommandTool Tool { get; }

    /// <summary>Argumentos úteis para auditoria, já separados por campo.</summary>
    public IReadOnlyDictionary<string, string?> AuditArguments { get; }

    internal IReadOnlyList<string> Arguments { get; }

    internal bool RequiresTarget { get; }

    internal bool UseUtf8Output { get; }

    internal static string Target() => TargetMarker;

    internal IReadOnlyList<string> ResolveArguments(string? target)
    {
        if (!RequiresTarget)
            return Arguments;
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("O comando precisa de um serial/UDID de destino.", nameof(target));
        var resolved = new string[Arguments.Count];
        for (var i = 0; i < Arguments.Count; i++)
            resolved[i] = Arguments[i] == TargetMarker ? target : Arguments[i];

        // adb/fastboot recebem o alvo ANTES do subcomando (`adb -s SERIAL shell …`).
        // Centralizar aqui evita que cada fábrica tenha de se lembrar do prefixo —
        // sem ele, o comando corria no equipamento errado quando havia dois ligados.
        // As ferramentas idevice* já trazem `-u <udid>` na posição histórica delas.
        return Tool is DeviceCommandTool.Adb or DeviceCommandTool.Fastboot
            ? ["-s", target, .. resolved]
            : resolved;
    }
}

/// <summary>Extra tipado de um broadcast Android.</summary>
public sealed record BroadcastExtra
{
    private BroadcastExtra(string name, string value, string type)
    {
        Name = name;
        Value = value;
        Type = type;
    }

    public string Name { get; }
    public string Value { get; }
    public string Type { get; }

    public static BroadcastExtra String(string name, string value)
    {
        Validate(name, value);
        return new BroadcastExtra(name, value, "--es");
    }

    /// <summary>
    /// JSON inteiro entre plicas. O serializador escreve plicas, aspas de texto
    /// e acentos como \uXXXX, por isso nada do que a pessoa escreveu consegue
    /// sair das plicas na shell do telemóvel.
    /// </summary>
    internal static BroadcastExtra Json(string name, System.Text.Json.Nodes.JsonObject value)
    {
        ValidateName(name);
        var text = value.ToJsonString();
        if (text.Contains('\'')) throw new ArgumentException("JSON com plicas por escapar.", nameof(value));
        return new BroadcastExtra(name, "'" + text + "'", "--es");
    }

    public static BroadcastExtra Int32(string name, int value)
    {
        ValidateName(name);
        return new BroadcastExtra(name, value.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ei");
    }

    public static BroadcastExtra Int64(string name, long value)
    {
        ValidateName(name);
        return new BroadcastExtra(name, value.ToString(System.Globalization.CultureInfo.InvariantCulture), "--el");
    }

    public static BroadcastExtra Boolean(string name, bool value)
    {
        ValidateName(name);
        return new BroadcastExtra(name, value ? "true" : "false", "--ez");
    }

    private static void Validate(string name, string value)
    {
        ValidateName(name);
        if (!DeviceValidation.IsSafeShellToken(value))
            throw new ArgumentException("Valor do extra contém metacaracteres de shell.", nameof(value));
    }

    private static void ValidateName(string name)
    {
        if (!DeviceValidation.IsValidExtraName(name))
            throw new ArgumentException("Nome do extra inválido.", nameof(name));
    }
}
