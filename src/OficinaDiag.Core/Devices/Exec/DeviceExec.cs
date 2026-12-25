using System.Text;

namespace OficinaDiag.Devices.Exec;

/// <summary>Ação de desfazer registada no audit log, quando existe.</summary>
public sealed record DeviceAuditUndo(
    string CommandId,
    IReadOnlyDictionary<string, string?> Arguments);

/// <summary>Metadados de receita ligados a uma escrita auditada — sem serial em claro.</summary>
public sealed record RecipeAuditContext(
    string RunId,
    string RecipeId,
    string RecipeVersion,
    int StepIndex,
    string DeviceKey,
    string StepAction);

/// <summary>Entidade estruturada que o AuditLog serializa depois de mascarar.</summary>
public sealed record DeviceAuditEntry(
    DateTimeOffset At,
    string CommandId,
    DeviceRisk Risk,
    string? Target,
    IReadOnlyDictionary<string, string?> Arguments,
    bool Completed,
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    bool Rejected,
    string? RejectReason,
    DeviceAuditUndo? Undo,
    RecipeAuditContext? Recipe = null);

/// <summary>Sink interno de auditoria — AuditLog é a implementação durable em produção.</summary>
public interface IDeviceAuditSink
{
    void Write(DeviceAuditEntry entry);
}

/// <summary>Resultado da execução do processo, sem interpretação de regra de negócio.</summary>
public sealed record DeviceExecResult
{
    public bool Started { get; init; }
    public bool Completed { get; init; }
    public int? ExitCode { get; init; }
    public string? StandardOutput { get; init; }
    public string StandardError { get; init; } = "";
    public bool TimedOut { get; init; }
    public bool Cancelled { get; init; }
    public bool Rejected { get; init; }
    public string? RejectReason { get; init; }

    /// <summary>Stdout quando existe; stderr ajuda os comandos adb que escrevem erros fora de stdout.</summary>
    public string? Output => StandardOutput ?? (StandardError.Length > 0 ? StandardError : null);

    public bool ExitOk => Completed && ExitCode == 0;

    internal static DeviceExecResult Reject(string reason) => new()
    {
        Rejected = true,
        RejectReason = reason,
    };

    internal static DeviceExecResult NotStarted(string stderr) => new()
    {
        StandardError = stderr,
    };
}

/// <summary>
/// Fronteira única de execução em dispositivos. Todos os adb/idevice passam
/// por aqui: validação do alvo, proteção de pacotes críticos, arranque sem
/// shell do Windows, timeout/cancelamento e auditoria estruturada.
/// </summary>
public sealed class DeviceExec
{
    internal delegate ToolProcessResult ProcessRunner(
        string exe,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken ct,
        Encoding? outputEncoding);

    private readonly string _adbPath;

    /// <summary>Caminho canónico do adb da release — consumido também pelo scrcpy, que o recebe por variável de ambiente.</summary>
    public string AdbPath => _adbPath;
    private readonly IDeviceAuditSink? _audit;
    private readonly ProcessRunner _runner;

    /// <summary>Executor de produção — audita no registo local partilhado.</summary>
    public DeviceExec(string adbPath) : this(adbPath, AuditLog.Default, null) { }

    /// <summary>Executor com sink explícito (testes ou integração futura).</summary>
    public DeviceExec(string adbPath, IDeviceAuditSink? audit) : this(adbPath, audit, null) { }

    /// <summary>Executor com os caminhos da release atual.</summary>
    public static DeviceExec CreateDefault(IDeviceAuditSink? audit = null) =>
        new(Path.Combine(AppContext.BaseDirectory, PackagePaths.AdbRelativePath), audit ?? AuditLog.Default);

    internal DeviceExec(string adbPath, IDeviceAuditSink? audit, ProcessRunner? runner)
    {
        _adbPath = adbPath;
        _audit = audit;
        _runner = runner ?? ((exe, args, ms, ct, enc) => ToolProcess.RunDetailed(exe, args, ms, ct, enc));
    }

    /// <summary>Executa um comando sem alvo (adb devices/connect/pair, fastboot devices).</summary>
    public Task<DeviceExecResult> ExecuteAsync(
        DeviceCommand command,
        int timeoutMs = 8000,
        CancellationToken ct = default,
        DeviceAuditUndo? undo = null,
        RecipeAuditContext? recipe = null) =>
        ExecuteCoreAsync(null, command, timeoutMs, ct, undo, recipe);

    /// <summary>Executa um comando no dispositivo identificado por serial/UDID.</summary>
    public Task<DeviceExecResult> ExecuteAsync(
        string target,
        DeviceCommand command,
        int timeoutMs = 8000,
        CancellationToken ct = default,
        DeviceAuditUndo? undo = null,
        RecipeAuditContext? recipe = null) =>
        ExecuteCoreAsync(target, command, timeoutMs, ct, undo, recipe);

    private Task<DeviceExecResult> ExecuteCoreAsync(
        string? target,
        DeviceCommand command,
        int timeoutMs,
        CancellationToken ct,
        DeviceAuditUndo? undo,
        RecipeAuditContext? recipe)
    {
        // CancellationToken.None de propósito: o token tem de chegar ao runner
        // mesmo se for pedido depois do arranque, para matar a árvore.
        // Thread própria: a espera pelo processo pode durar minutos.
        return Task.Factory.StartNew(() => ExecuteCore(target, command, timeoutMs, ct, undo, recipe),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private DeviceExecResult ExecuteCore(
        string? target,
        DeviceCommand command,
        int timeoutMs,
        CancellationToken ct,
        DeviceAuditUndo? undo,
        RecipeAuditContext? recipe)
    {
        string? reject = null;
        IReadOnlyList<string>? args = null;

        if (command.RequiresTarget && !ValidTarget(command.Tool, target))
            reject = "invalid-target";
        else if (ProtectedPackage(command) is not null)
            reject = "protected-package";
        else
        {
            try { args = command.ResolveArguments(target); }
            catch (ArgumentException) { reject = "invalid-target"; }
        }

        DeviceExecResult result;
        if (reject is not null)
        {
            result = DeviceExecResult.Reject(reject);
        }
        else if (ct.IsCancellationRequested)
        {
            result = new DeviceExecResult { Cancelled = true };
        }
        else
        {
            var exe = ResolveTool(command.Tool);
            if (exe is null)
            {
                result = DeviceExecResult.NotStarted("tool-not-found");
            }
            else
            {
                var raw = _runner(exe, args!, timeoutMs, ct,
                    command.UseUtf8Output ? Encoding.UTF8 : null);
                result = new DeviceExecResult
                {
                    Started = raw.Started,
                    Completed = raw.Completed,
                    ExitCode = raw.ExitCode,
                    StandardOutput = raw.Stdout,
                    StandardError = raw.Stderr,
                    TimedOut = raw.TimedOut,
                    Cancelled = raw.Cancelled,
                };
            }
        }

        WriteAudit(command, target, result, undo, recipe);
        return result;
    }

    private void WriteAudit(DeviceCommand command, string? target, DeviceExecResult result, DeviceAuditUndo? undo, RecipeAuditContext? recipe)
    {
        if (_audit is null || command.Risk == DeviceRisk.Leitura)
            return;
        try
        {
            _audit.Write(new DeviceAuditEntry(
                DateTimeOffset.UtcNow,
                command.Id,
                command.Risk,
                target,
                command.AuditArguments,
                result.Completed,
                result.ExitCode,
                result.TimedOut,
                result.Cancelled,
                result.Rejected,
                result.RejectReason,
                undo,
                recipe));
        }
        catch
        {
            // Auditoria é observabilidade local — nunca pode transformar uma
            // operação de manutenção já executada numa falha para o técnico.
        }
    }

    private static string? ProtectedPackage(DeviceCommand command)
    {
        if (command.Id is not ("android.uninstall" or "android.disable-user"))
            return null;
        var package = command.Arguments.Count > 0 ? command.Arguments[^1] : null;
        return package is not null && AndroidProtectedPackages.IsCritical(package)
            ? package
            : null;
    }

    internal static bool ValidTarget(DeviceCommandTool tool, string? target) => tool switch
    {
        DeviceCommandTool.Adb or DeviceCommandTool.Fastboot => DeviceValidation.IsValidAdbSerial(target),
        _ => DeviceValidation.IsValidIosUdid(target),
    };

    internal static IReadOnlyList<string> BuildArguments(DeviceCommand command, string? target) =>
        command.ResolveArguments(target);

    internal string? ResolveTool(DeviceCommandTool tool)
    {
        if (tool == DeviceCommandTool.Adb)
            return File.Exists(_adbPath) ? _adbPath : null;

        var adbDir = Path.GetDirectoryName(_adbPath) ?? AppContext.BaseDirectory;
        if (tool == DeviceCommandTool.Fastboot)
        {
            var fastboot = Path.Combine(adbDir, "fastboot.exe");
            return File.Exists(fastboot) ? fastboot : null;
        }

        var name = tool switch
        {
            DeviceCommandTool.IdeviceDiagnostics => "idevicediagnostics.exe",
            DeviceCommandTool.IdeviceCrashReport => "idevicecrashreport.exe",
            DeviceCommandTool.IdeviceInstaller => "ideviceinstaller.exe",
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };
        return ResolveIosTool(name);
    }

    private static string? ResolveIosTool(string name)
    {
        // Os utilitários iOS ficam ao lado do exe no publish; em dev o NuGet
        // deixa-os em runtimes/win-x64/native — a resolução é relativa à app,
        // não ao adb.
        var baseDir = AppContext.BaseDirectory;
        var exe = Path.Combine(baseDir, name);
        if (File.Exists(exe)) return exe;
        exe = Path.Combine(baseDir, "runtimes", "win-x64", "native", name);
        return File.Exists(exe) ? exe : null;
    }
}
