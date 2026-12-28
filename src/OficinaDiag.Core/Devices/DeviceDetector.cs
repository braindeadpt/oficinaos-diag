using System.IO;
using System.Text.RegularExpressions;
using OficinaDiag.Log;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Devices;

public enum DeviceKind { Android, Ios }

/// <param name="State">ready | unauthorized | recovery | sideload | fastboot | offline | brom | edl | odin | dfu | iosrecovery</param>
public sealed record DetectedDevice(DeviceKind Kind, string Id, string Label, string State = "ready")
{
    /// <summary>
    /// O modo tipado (Fase 1 do pipeline): derivado de <see cref="Kind"/> +
    /// <see cref="State"/> — "ready" significa Android normal num Android e
    /// iOS normal num iPhone (o estado vem de fontes diferentes: adb vs
    /// usbmux).
    /// </summary>
    public DeviceMode Mode =>
        State is "ready" or "device"
            ? (Kind == DeviceKind.Ios ? DeviceMode.IosNormal : DeviceMode.AndroidReady)
            : DeviceModeMapping.FromState(State);
}

/// <summary>
/// Polls adb and libimobiledevice for connected devices and raises events on
/// attach/detach. Pure polling — simple and robust on Windows.
/// </summary>
public sealed class DeviceDetector : IDisposable
{
    private readonly string _adbPath;
    private readonly DeviceExec _exec;
    private readonly IosCollector _ios = new();
    private readonly Timer _timer;
    private readonly Dictionary<string, DetectedDevice> _seen = new();
    private readonly Func<IReadOnlyList<DetectedDevice>> _current;
    private readonly Func<IReadOnlyList<DetectedDevice>> _adbSource;
    private readonly Func<IReadOnlyList<string>> _iosSource;
    private readonly Func<IReadOnlyList<DetectedDevice>> _serviceModesSource;
    private long _serviceModesFailedAt = -1;   // TickCount64 do último registo; -1 = sem falha
    private long _serverRecoveryAt = -1;       // TickCount64 da última recuperação tentada
    private int _polling;
    private int _adbFailedRounds;              // rondas seguidas em que o adb não respondeu como deve ser

    /// <summary>
    /// Rondas falhadas seguidas em que se mantêm os Androids já vistos. Não ler
    /// a lista não é o mesmo que a lista vir vazia: tratar uma falha solta como
    /// cabo desligado cancelava leituras de minutos com o telemóvel ligado.
    /// </summary>
    internal const int MaxAdbFailedRounds = 3;

    /// <summary>
    /// Uma tentativa por janela de 30 s — suficiente para sarar sem martelar
    /// o tools/ cada poll. Corre na thread do timer: o pior caso bloqueia a
    /// ronda atual, nunca a UI (o poll já vive fora dela).
    /// </summary>
    private readonly Func<bool>? _foreignAdbRunning;

    private bool MaybeRecoverServer()
    {
        var agora = Environment.TickCount64;
        if (_serverRecoveryAt >= 0 && agora - _serverRecoveryAt < AdbServerRecovery.MinIntervalMs) return false;
        _serverRecoveryAt = agora;
        AppLog.Write("DeviceDetector: servidor adb sem resposta — a tentar recuperar");
        var ok = AdbServerRecovery.TryRecover(_exec, _adbPath, _foreignAdbRunning);
        AppLog.Write(ok
            ? "DeviceDetector: servidor adb recuperado"
            : "DeviceDetector: servidor adb continua sem resposta depois da recuperação");
        return ok;
    }

    public event Action<DetectedDevice>? Attached;
    public event Action<DetectedDevice>? Detached;

    public bool AdbAvailable => File.Exists(_adbPath);

    public DeviceDetector(string adbPath)
    {
        _adbPath = adbPath;
        _exec = new DeviceExec(adbPath);
        _current = Current;
        _adbSource = AdbDevices;
        _iosSource = () => _ios.ListDevices();
        _serviceModesSource = ServiceModeUsb.List;
        _timer = new Timer(_ => Poll(), null, 0, 2000);
    }

    /// <summary>Seam de teste para o caminho real do adb: exec falso, sem
    /// timer — a ronda corre à mão e a recuperação do servidor é exercitável.</summary>
    internal DeviceDetector(string adbPath, DeviceExec exec, Func<bool>? foreignAdbRunning = null)
    {
        _adbPath = adbPath;
        _exec = exec;
        _foreignAdbRunning = foreignAdbRunning;
        _current = Current;
        _adbSource = AdbDevices;
        _iosSource = static () => Array.Empty<string>();
        _serviceModesSource = static () => Array.Empty<DetectedDevice>();
        _timer = new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Seam de teste: fonte falsa e sem timer — a ronda é chamada à mão com
    /// <see cref="Poll"/>, para exercitar anexar/refrescar/desanexar, a guarda
    /// de reentrância e o handler que rebenta sem adb nem espera de 2 s.
    /// </summary>
    internal DeviceDetector(Func<IReadOnlyList<DetectedDevice>> source)
    {
        _adbPath = "";
        _exec = new DeviceExec("");
        _current = source;
        _adbSource = static () => Array.Empty<DetectedDevice>();
        _iosSource = static () => Array.Empty<string>();
        _serviceModesSource = static () => Array.Empty<DetectedDevice>();
        _timer = new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Seam de teste da composição real de <see cref="Current"/>: adb, iOS e
    /// modos de serviço injectados à parte — permite simular a falha de UMA
    /// fonte (ex.: ServiceModeUsb a rebentar) com as outras a encontrar
    /// aparelhos, que é o que o detector tem de sobreviver.
    /// </summary>
    internal DeviceDetector(
        Func<IReadOnlyList<DetectedDevice>> adbSource,
        Func<IReadOnlyList<string>> iosSource,
        Func<IReadOnlyList<DetectedDevice>> serviceModesSource)
    {
        _adbPath = "";
        _exec = new DeviceExec("");
        _current = Current;
        _adbSource = adbSource;
        _iosSource = iosSource;
        _serviceModesSource = serviceModesSource;
        _timer = new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
    }

    private List<DetectedDevice> Current()
    {
        var found = new List<DetectedDevice>();
        found.AddRange(_adbSource());

        try
        {
            foreach (var udid in _iosSource())
                found.Add(new DetectedDevice(DeviceKind.Ios, udid, "iPhone/iPad"));
        }
        catch { /* usbmuxd indisponível */ }

        // Modos de serviço invisíveis ao adb/fastboot/idevice (EDL, Odin,
        // DFU, recovery iOS): só vale a pena procurar quando não há aparelho
        // `ready` desse kind — mesmo padrão do fastboot.exe acima.
        var needAndroid = !found.Any(d => d.Kind == DeviceKind.Android && d.State == "ready");
        var needIos = !found.Any(d => d.Kind == DeviceKind.Ios && d.State == "ready");
        if (needAndroid || needIos)
        {
            // Sem try/catch uma falha aqui (ex.: System.Management não resolve
            // no contexto da app — issue #63) propagava-se para Poll e
            // deitava fora a ronda inteira: o Samsung que o adb já tinha
            // encontrado nunca chegava ao _seen. Regista-se uma vez por
            // série de falhas + lembrete a cada 5 min — o poll corre a cada
            // 2 s (o log enchia-se da mesma exceção) e o upload de suporte
            // envia só a cauda do ficheiro, por isso a entrada única podia
            // ficar de fora dum incidente prolongado.
            IReadOnlyList<DetectedDevice> modes;
            try
            {
                modes = _serviceModesSource();
                _serviceModesFailedAt = -1;
            }
            catch (Exception ex)
            {
                // TickCount64 é monótono — um acerto do relógio do sistema
                // não atrasa o lembrete como atrasaria com DateTime.UtcNow.
                var agora = Environment.TickCount64;
                if (_serviceModesFailedAt < 0 || agora - _serviceModesFailedAt >= 5 * 60 * 1000)
                {
                    AppLog.Exception("DeviceDetector.ServiceModes", ex);
                    _serviceModesFailedAt = agora;
                }
                modes = Array.Empty<DetectedDevice>();
            }
            if (needAndroid) found.AddRange(modes.Where(d => d.Kind == DeviceKind.Android));
            if (needIos) found.AddRange(modes.Where(d => d.Kind == DeviceKind.Ios));
        }

        return found;
    }

    /// <summary>
    /// `adb devices` + fallback `fastboot devices`. Melhor-esforço: qualquer
    /// falha devolve lista vazia — uma fonte não derruba as restantes.
    /// </summary>
    private List<DetectedDevice> AdbDevices()
    {
        var found = new List<DetectedDevice>();
        if (!AdbAvailable) { _adbFailedRounds++; return found; }

        var read = false;
        var startedAt = Environment.TickCount64;
        try
        {
            var result = _exec.ExecuteAsync(AdbCommands.ListLongDevices(), 5000)
                .GetAwaiter().GetResult();
            if (result.StandardOutput is not null)
                found.AddRange(ParseAdbDevices(result.StandardOutput));
            read = result.ExitOk;
            if (!read && _adbFailedRounds == 0)
                AppLog.Write($"DeviceDetector: adb devices falhou em {Environment.TickCount64 - startedAt} ms "
                    + $"(arrancou={result.Started}, tempo={result.TimedOut}, saída={result.ExitCode?.ToString() ?? "nenhuma"})");

            // Servidor enfiado: com o cabo ligado e o Windows a ver as
            // interfaces, o adb devolve vazio e o operador julga o telemóvel
            // desligado. A decisão avalia SÓ o resultado do adb, antes de
            // misturar o fastboot — um aparelho no bootloader é prova de
            // fastboot são, não de adb são. Recuperação throttled.
            // Um atraso solto não chega: reiniciar o servidor corta todos os
            // comandos em curso, e com eles uma leitura de minutos.
            if (ShouldAttemptServerRecovery(found.Count, result.StandardError,
                    result.TimedOut && _adbFailedRounds > 0)
                && MaybeRecoverServer())
            {
                // Recuperação confirmada: reler já — devolver a lista vazia
                // da leitura falhada emitia um «desligado do USB» falso por
                // uma ronda inteira (e o Destacado derrubava estado da UI).
                var retry = _exec.ExecuteAsync(AdbCommands.ListLongDevices(), 5000)
                    .GetAwaiter().GetResult();
                if (retry.StandardOutput is not null)
                    found.AddRange(ParseAdbDevices(retry.StandardOutput));
                // Um servidor acabado de nascer ainda pode não ter visto o
                // telemóvel: lista vazia aqui não prova cabo desligado.
                read = retry.ExitOk && found.Count > 0;
            }

            // `fastboot devices` custa um processo: só vale a pena
            // quando nenhum Android chegou a `ready` (bootloader/recovery).
            if (!found.Any(d => d.State == "ready")) found.AddRange(FastbootDevices());
        }
        catch { /* adb falhou — ignora nesta ronda */ }
        _adbFailedRounds = read ? 0 : _adbFailedRounds + 1;
        return found;
    }

    /// <summary>
    /// Decisão de recuperação do servidor — pura para o teste a exercitar
    /// sem adb. Dois sinais, ambos só com lista vazia (um servidor que
    /// entrega aparelhos está são por definição): assinatura de protocolo
    /// no stderr, ou timeout — um servidor que aceita a ligação mas nunca
    /// responde expira sem escrever erro nenhum. Avaliado ANTES de misturar
    //  o fastboot na lista: um aparelho no bootloader não é prova de adb são.
    /// </summary>
    internal static bool ShouldAttemptServerRecovery(int devicesFound, string standardError, bool timedOut) =>
        devicesFound == 0
        && (AdbServerRecovery.LooksLikeServerFailure(standardError) || timedOut);

    /// <summary>
    /// Parse do stdout do `adb devices`. O estado importa: `recovery`/
    /// `sideload`/`unauthorized` não têm OS completo, por isso o scan trata-os
    /// à parte. O adb.exe do Windows emite CRLF — sem o `\r?` o `$` multiline
    /// não casa e o detetor ignora todos os Androids (bug: só descoberto com
    /// um telefone real ligado).
    /// </summary>
    internal static List<DetectedDevice> ParseAdbDevices(string output)
    {
        var found = new List<DetectedDevice>();
        // A listagem longa alinha com espaços. Só aceitar estados conhecidos nesse
        // formato, para o cabeçalho e as mensagens do servidor não virarem aparelhos.
        const string line = @"^([\w.:@-]+)(?:\t(\w+)| +(device|unauthorized|offline|recovery|sideload|bootloader|rescue|authorizing))(?:[ \t]+([^\r\n]*))?\r?$";
        foreach (Match m in Regex.Matches(output, line, RegexOptions.Multiline))
        {
            var id = m.Groups[1].Value;
            var state = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            if (IsOfflineEmulator(id, state)) continue;
            found.Add(state switch
            {
                "device" => new DetectedDevice(DeviceKind.Android, id, AndroidLabel(m.Groups[4].Value, id)),
                "unauthorized" => new DetectedDevice(DeviceKind.Android, id + "!",
                    "Android (autorizar no telefone)", "unauthorized"),
                "recovery" => new DetectedDevice(DeviceKind.Android, id + "!",
                    "Android em recovery", "recovery"),
                "sideload" => new DetectedDevice(DeviceKind.Android, id + "!",
                    "Android em sideload", "sideload"),
                _ => new DetectedDevice(DeviceKind.Android, id + "!",
                    $"Android ({state})", state),
            });
        }
        return found;
    }

    // O modelo vem na mesma ronda USB. Nunca mostrar o serial ou a linha de transporte como nome.
    private static string AndroidLabel(string fields, string id)
    {
        var code = Regex.Match(fields, @"(?:^|\s)model:([\w./+-]{2,64})(?=\s|$)").Groups[1].Value;
        if (code.Length == 0 || code.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || code.Contains(id, StringComparison.OrdinalIgnoreCase)) return "Android";
        return ModelNameTable.Lookup(code) ?? code.Replace('_', ' ');
    }

    /// <summary>
    /// No Windows o servidor ADB sonda portas locais 5555..5585 e devolve
    /// `emulator-5554 offline` sempre que outro processo local ocupa uma porta.
    /// Um emulador offline não é um telemóvel ligado; aparelhos físicos offline
    /// e emuladores ativos (device/unauthorized) mantêm-se visíveis.
    /// </summary>
    private static bool IsOfflineEmulator(string id, string state) =>
        state.Equals("offline", StringComparison.OrdinalIgnoreCase)
        && id.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Snapshot do último polling — alimenta o seletor multi-dispositivo.</summary>
    public IReadOnlyList<DetectedDevice> ConnectedDevices
    {
        get { lock (_seen) return _seen.Values.ToArray(); }
    }

    /// <summary>
    /// `fastboot devices` apanha Androids presos no bootloader — o adb não os
    /// vê. Só corre quando o `fastboot.exe` está ao lado do adb (tools/).
    /// </summary>
    private IEnumerable<DetectedDevice> FastbootDevices()
    {
        var output = _exec.ExecuteAsync(AdbCommands.FastbootDevices(), 2000)
            .GetAwaiter().GetResult().StandardOutput;
        if (output is null) yield break;
        foreach (Match m in Regex.Matches(output, @"^([\w.:@-]+)\tfastboot\r?$", RegexOptions.Multiline))
            yield return new DetectedDevice(DeviceKind.Android, m.Groups[1].Value + "!",
                "Android em fastboot", "fastboot");
    }

    /// <summary>
    /// Uma entrada por UDID: o mesmo aparelho pode vir enumerado por dois
    /// transportes na mesma ronda (iPhone por USB e por Wi-Fi), e o último
    /// enumerado é o mais fresco. Puro para o teste o poder exercitar sem
    /// adb nem timer — um <c>ToDictionary</c> direto rebentava com duplicate
    /// key e a ronda inteira era perdida.
    /// </summary>
    internal static Dictionary<string, DetectedDevice> DedupeById(IEnumerable<DetectedDevice> devices)
    {
        var byId = new Dictionary<string, DetectedDevice>();
        foreach (var d in devices) byId[d.Id] = d;
        return byId;
    }

    /// <summary>
    /// Guarda de reentrância: os callbacks do timer sobrepõem-se no thread
    /// pool (um scan adb/iOS lento, ~5 s, reentrava na ronda anterior), o
    /// <c>_seen</c> não é thread-safe e os eventos saíam duplicados.
    /// </summary>
    internal bool BeginPoll() => Interlocked.Exchange(ref _polling, 1) == 0;

    internal void EndPoll() => Volatile.Write(ref _polling, 0);

    internal void Poll()
    {
        if (!BeginPoll()) return;
        try
        {
            PollOnce();
        }
        catch (Exception ex)
        {
            // An exception escaping a Timer callback terminates the process.
            // A throwing event handler (e.g. dispatcher already shut down)
            // must not kill the app — log and keep polling.
            AppLog.Exception("DeviceDetector.Poll", ex);
        }
        finally
        {
            EndPoll();
        }
    }

    /// <summary>Uma ronda: anexa, refresca e desanexa. Sem timer nem guarda.</summary>
    internal void PollOnce()
    {
        var now = DedupeById(_current());
        List<DetectedDevice>? attached = null, detached = null;
        var adbUnread = _adbFailedRounds is > 0 and <= MaxAdbFailedRounds;
        lock (_seen)
        {
            foreach (var (id, d) in now)
                if (_seen.Remove(id)) _seen[id] = d;   // refresca label (unauthorized→device)
                else { _seen[id] = d; (attached ??= new()).Add(d); }
            foreach (var (id, d) in _seen.ToArray())
            {
                if (now.ContainsKey(id)) continue;
                // Só o MESMO telemóvel visto noutro estado (fastboot) prova que
                // saiu deste; outro aparelho na bancada não prova nada.
                if (adbUnread && d.Kind == DeviceKind.Android
                    && !now.Keys.Any(k => DeviceIds.Same(k, id))) continue;
                _seen.Remove(id);
                (detached ??= new()).Add(d);
            }
        }
        // Eventos FORA do lock: os handlers fazem Dispatcher.Invoke síncrono —
        // invocá-los com _seen tomado era um deadlock latente contra qualquer
        // chamada da UI a SeenById/SeenCount.
        if (attached is not null) foreach (var d in attached) Attached?.Invoke(d);
        if (detached is not null) foreach (var d in detached) Detached?.Invoke(d);
    }

    internal int SeenCount { get { lock (_seen) return _seen.Count; } }

    internal DetectedDevice? SeenById(string id) { lock (_seen) return _seen.GetValueOrDefault(id); }

    public void Dispose() => _timer.Dispose();
}
