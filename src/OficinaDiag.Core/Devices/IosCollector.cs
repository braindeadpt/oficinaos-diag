using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using iMobileDevice;
using iMobileDevice.iDevice;
using iMobileDevice.Lockdown;
using iMobileDevice.Plist;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Devices;

/// <summary>
/// Collects a DeviceReport from an iPhone over USB via libimobiledevice.
/// Needs the Apple USB driver (iTunes / Apple Devices app) for Windows to see
/// the device, plus "Trust this computer" accepted on the phone.
/// </summary>
public sealed class IosCollector
{
    private readonly IiDeviceApi _idevice = LibiMobileDevice.Instance.iDevice;
    private readonly ILockdownApi _lockdown = LibiMobileDevice.Instance.Lockdown;
    private readonly IPlistApi _plist = LibiMobileDevice.Instance.Plist;

    public IReadOnlyList<string> ListDevices()
    {
        // Native direto: o wrapper managed (ReadOnlyCollection<string>) nunca
        // chama idevice_device_list_free — o char** ficava alocado e cada poll
        // do DeviceDetector vazava N ponteiros. Aqui controlamos a vida toda.
        var count = 0;
        var ret = iDeviceNativeMethods.idevice_get_device_list(out IntPtr listPtr, ref count);
        if (ret != iDeviceError.Success || listPtr == IntPtr.Zero || count <= 0)
            return Array.Empty<string>();
        try
        {
            var udids = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var p = Marshal.ReadIntPtr(listPtr, i * IntPtr.Size);
                var s = p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);
                if (!string.IsNullOrEmpty(s)) udids.Add(s!);
            }
            return udids;
        }
        finally
        {
            iDeviceNativeMethods.idevice_device_list_free(listPtr);
        }
    }

    private string? GetValue(LockdownClientHandle client, string? domain, string key)
    {
        try
        {
            if (_lockdown.lockdownd_get_value(client, domain!, key, out var node) != LockdownError.Success)
                return null;
            using (node)
            {
                switch (_plist.plist_get_node_type(node))
                {
                    case PlistType.String:
                        _plist.plist_get_string_val(node, out var s);
                        return s;
                    case PlistType.Uint:
                        ulong u = 0;
                        _plist.plist_get_uint_val(node, ref u);
                        return u.ToString();
                    case PlistType.Boolean:
                        var ch = '\0';
                        _plist.plist_get_bool_val(node, ref ch);
                        return ch == '\x01' ? "true" : "false";
                    default:
                        return null;
                }
            }
        }
        catch { return null; }
    }

    /// <summary>
    /// O iPhone é single-client no diagnostics_relay e no lockdownd: um scan e
    /// o ticker no mesmo UDID têm de esperar um pelo outro em vez de colidir.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DeviceLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private static SemaphoreSlim LockFor(string udid) =>
        DeviceLocks.GetOrAdd(udid, _ => new SemaphoreSlim(1, 1));

    public async Task<DeviceReport> CollectAsync(string udid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var gate = LockFor(udid);
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(5), ct))
        {
            var busy = new DeviceReport { Platform = "ios" };
            busy.Device.Serial = udid;
            busy.Set("scan", "fail", null,
                "USB ocupado — outro scan deste iPhone está a correr; tenta de novo em instantes");
            return busy;
        }
        return await CollectLockedAsync(udid, gate, ct);
    }

    private async Task<DeviceReport> CollectLockedAsync(string udid, SemaphoreSlim gate, CancellationToken ct)
    {
        var gateHandedOff = false;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var r = new DeviceReport { Platform = "ios" };
            r.Device.Serial = udid;
            var collectToken = cts.Token;

            var collect = Task.Run(() =>
        {
            if (_idevice.idevice_new(out var device, udid) != iDeviceError.Success)
            {
                r.Set("scan", "fail", null, "Não consegui abrir o dispositivo — driver Apple em falta?");
                return;
            }
            using (device)
            {
                if (_lockdown.lockdownd_client_new_with_handshake(
                        device, out var client, "OficinaDiag") != LockdownError.Success)
                {
                    r.Set("scan", "fail", null,
                        "Emparelhamento recusado — desbloqueie o iPhone e aceite «Confiar neste computador»");
                    return;
                }
                using (client)
                {
                    r.Device.Os = "iOS";
                    r.Device.Model = GetValue(client, null, "ProductType");   // ex.: iPhone14,2
                    r.Device.Brand = "Apple";
                    r.Device.OsVersion = GetValue(client, null, "ProductVersion");

                    // DeviceName é o nome pessoal do cliente ("iPhone de Maria") e
                    // nunca vai para o relatório/histórico. O modelo comercial sai
                    // da tabela local a partir do ProductType.
                    var serial = GetValue(client, null, "SerialNumber");
                    var identity = IosDecisions.IdentityModel(r.Device.Model);
                    r.Device.MarketingName = ModelNameTable.Lookup(r.Device.Model);
                    r.Set("identity.model", identity.Status, identity.Value, identity.Note);
                    r.Set("identity.serial", "info", serial);
                    if (!string.IsNullOrWhiteSpace(serial))
                        r.Device.Serial = serial!;
                    r.Set("os.version", "info", $"{r.Device.Os} {r.Device.OsVersion}",
                        $"build {GetValue(client, null, "BuildVersion")}");

                    // Não ativado ≠ Activation Lock, mas fica preso no ecrã
                    // "Hello" — não se pode revender sem confirmar a conta.
                    var act = GetValue(client, null, "ActivationState");
                    r.Set("device.activation",
                        act is null ? "skipped" : act == "Activated" ? "pass" : "warn",
                        act,
                        act is null ? "estado de ativação não exposto por USB"
                            : act == "Activated" ? "equipamento ativado e funcional"
                            : "não ativado — pode estar preso no ecrã de ativação; verificar iCloud lock");
                    var simStatus = GetValue(client, null, "SIMStatus")
                        ?.Replace("kCTSIMSupportSIMStatus", "");
                    r.Set("device.sim",
                        simStatus?.Contains("Locked") == true ? "warn" : "info",
                        simStatus,
                        simStatus?.Contains("Locked") == true
                            ? "SIM bloqueado — PIN do cartão ou lock de operadora"
                            : null);
                    r.Set("device.wifi", "info", GetValue(client, null, "WiFiAddress"));
                    r.Set("security.password", "info", GetValue(client, null, "PasswordProtected"),
                        "código de desbloqueio definido");

                    // Modem — o domínio interno expõe a baseband; fallback ao
                    // domínio nulo para iOS que a rejeitem no interno.
                    var baseband = GetValue(client, "com.apple.mobile.internal", "BasebandVersion")
                        ?? GetValue(client, null, "BasebandVersion");
                    if (baseband is not null)
                        r.Set("device.baseband", "info", baseband, "firmware do modem — afeta rede/SIM");
                    var iccid = GetValue(client, null, "IntegratedCircuitCardIdentity");
                    if (iccid is not null)
                        r.Set("identity.iccid", "info", iccid, "nº do cartão SIM físico");

                    // Flags de bloqueio — honestas: o que não é consultável por
                    // USB fica "skipped", nunca fingido.
                    var supervised = GetValue(client, null, "IsSupervised")
                        ?? GetValue(client, "com.apple.mobile.supervision", "IsSupervised");
                    if (supervised is not null)
                        r.Set("security.mdm", Truthy(supervised) ? "warn" : "pass",
                            Truthy(supervised) ? "supervisionado (MDM)" : "sem supervisão",
                            Truthy(supervised)
                                ? "perfil de gestão (supervisionado) — pode estar preso a uma empresa ou leasing; confirma em Definições → Geral → VPN e Gestão de Dispositivo"
                                : "perfis MDM de consumidor são raros — se houver dúvida, confirma em Definições → Geral → VPN e Gestão de Dispositivo");
                    else
                        r.Set("security.mdm", "skipped", "indeterminado",
                            "IsSupervised não veio nos domínios nulo/com.apple.mobile.supervision — " +
                            "confirma em Definições → Geral → VPN e Gestão de Dispositivo");
                    // Find My / Activation Lock não existe em nenhum domínio
                    // lockdown — skipped honesto + o caminho guiado no iPhone.
                    r.Set("security.findmy", "skipped", "indeterminado",
                        "Find My / Activation Lock não é consultável por USB — pede ao cliente que desligue à tua frente: " +
                        "Definições → [Nome Apple ID] → Find My → Find My iPhone (pede a palavra-passe); alternativa: iCloud.com → Find My");

                    // Storage — o espaço de dados vive no domínio disk_usage;
                    // TotalDiskCapacity no domínio nulo serve de fallback.
                    // IosDecisions.Storage decide: total por ler = check
                    // ausente; livre por ler = skipped (nunca "0 GB" por
                    // omissão, que pareceria disco cheio).
                    if (IosDecisions.Storage(
                            GetValue(client, "com.apple.disk_usage", "TotalDataCapacity")
                            ?? GetValue(client, null, "TotalDiskCapacity"),
                            GetValue(client, "com.apple.disk_usage", "TotalDataAvailable")
                            ?? GetValue(client, null, "TotalDataAvailable")) is { } storage)
                        r.Set("storage", storage.Status, storage.Value, storage.Note);

                    var imei = GetValue(client, null, "InternationalMobileEquipmentIdentity");
                    if (imei is not null)
                        r.Set("identity.imei", "info", imei);

                    // Battery — com.apple.mobile.battery domain
                    var battLevel = GetValue(client, "com.apple.mobile.battery", "BatteryCurrentCapacity");
                    var battCharging = GetValue(client, "com.apple.mobile.battery", "BatteryIsCharging");
                    r.Set("battery.level", "info",
                        battLevel is null ? null : $"{battLevel}%",
                        battCharging == "true" ? "a carregar" : null);

                    var cycles = GetValue(client, null, "BatteryCycleCount");
                    if (int.TryParse(cycles, out var c))
                        r.Set("battery.cycles", c > 800 ? "warn" : "info", c.ToString());

                    // O iOS recente recusa o MobileGestalt; o lockdownd dá os mesmos dados.
                    ApplySpecs(r, key => GetValue(client, null, key));

                    r.Set("scan", "pass", "completo", "Recolha via libimobiledevice");
                }

                // Bateria a sério: ciclos + capacidade vs design vivem na
                // IORegistry (AppleSmartBattery) — só acessível via
                // diagnostics_relay, não pelo lockdownd.
                if (!collectToken.IsCancellationRequested)
                    CollectBatteryHealth(r, udid, collectToken);

                // MobileGestalt: part number, cor, região, ecrã — os dados que
                // uma loja precisa para grading de usados.
                if (!collectToken.IsCancellationRequested)
                    CollectGestalt(r, udid, collectToken);

                // Panic/crash logs do dispositivo — kernel panics apontam a
                // componente de hardware a falhar; crashes de apps são info.
                if (!collectToken.IsCancellationRequested)
                    CollectCrashLogs(r, udid, collectToken);
            }
        });

        // O handshake lockdownd pode bloquear quando outra app do Windows
        // (Fotos/AutoPlay) tem o iPhone ocupado, mas a recolha completa soma
        // lockdownd + bateria (15 s) + gestalt (15 s) + crash logs (25 s):
        // 75 s evita cortar recolhas válidas mantendo um teto defensivo.
        var finished = await Task.WhenAny(collect, Task.Delay(TimeSpan.FromSeconds(75), cts.Token));
        if (finished != collect)
        {
            cts.Cancel(); // a task não morre na hora, mas salta as secções restantes
            // A task órfã ainda segura o iPhone por USB: o CTS e o lock do
            // UDID só são libertados quando ela terminar, evitando colisões
            // com um novo scan ou com o ticker.
            gateHandedOff = true;
            // Se a chamada nativa bloquear para sempre (o cenário que o timeout
            // protege), a task nunca termina — sem teto o UDID ficava trancado
            // até reiniciar a app. Ao fim de 5 minutos liberta-se na mesma:
            // uma colisão de scans é recuperável, um lockout permanente não.
            _ = Task.Run(async () =>
            {
                var fim = await Task.WhenAny(collect, Task.Delay(TimeSpan.FromMinutes(5)));
                if (fim == collect)
                {
                    _ = collect.Exception;
                    cts.Dispose();
                }
                // No caminho do teto o CTS fica por libertar de propósito:
                // a task órfã ainda pode registar cancelamentos nele.
                gate.Release();
            });

            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            // A task órfã pode estar a meio de CollectBatteryHealth/Gestalt e
            // continuar a chamar Set() no `r` original — devolvemos uma cópia
            // destacada que ela já não alcança, senão a UI enumera Results
            // enquanto a task escreve (InvalidOperationException + relatório
            // a mudar depois de apresentado).
            var detached = new DeviceReport
            {
                Platform = r.Platform,
                LogsText = r.LogsText,
                Device =
                {
                    Serial = r.Device.Serial,
                    Brand = r.Device.Brand,
                    Model = r.Device.Model,
                    MarketingName = r.Device.MarketingName,
                    Os = r.Device.Os,
                    OsVersion = r.Device.OsVersion,
                },
            };
            foreach (var kv in r.SnapshotResults())
                detached.Results[kv.Key] = kv.Value;
            detached.Set("scan", "fail", null,
                "Timeout — fecha a janela de importação de fotos do Windows e tenta de novo");
            return detached;
        }

        // Recolha concluída: o delay ainda estava armado — cancela-o já.
        cts.Cancel();

        // Se a abertura USB ou o emparelhamento já falharam, não faz sentido
        // perder mais tempo no installation_proxy.
        if (r.Results.TryGetValue("scan", out var scanStatus) && scanStatus.Status == "fail")
            return r;

        // Inventário de apps via installation_proxy — "o que ocupa espaço"
        // no iPhone sem jailbreak (Fase D do Diag Pro). Corre DEPOIS do
        // prazo do scan e com orçamento próprio: um browse lento ou um
        // serviço que não responde marca só ios.apps.* como skipped —
        // nunca scan=fail (o timeout global já não o pode alcançar).
        var apps = await new IosAppManager()
            .ListBoundedAsync(udid, IosAppManager.ScanBudgetMs, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (key, reading) in IosAppDecisions.Checks(apps))
            r.Set(key, reading.Status, reading.Value, reading.Note);

        return r;
        }
        finally
        {
            if (!gateHandedOff)
            {
                cts.Dispose();
                gate.Release();
            }
        }
    }

    /// <summary>
    /// Ferramentas idevice*.exe — no publish ficam ao lado do exe; em builds de
    /// dev (`dotnet run`) o NuGet deixa-as em runtimes\win-x64\native\.
    /// Interna: o IosAppManager usa-a para o ideviceinstaller.
    /// </summary>
    internal static string? ToolPath(string name)
    {
        var baseDir = AppContext.BaseDirectory;
        var exe = Path.Combine(baseDir, name);
        if (File.Exists(exe)) return exe;
        exe = Path.Combine(baseDir, "runtimes", "win-x64", "native", name);
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>
    /// UDIDs vêm de usbmuxd — não confiáveis. Um UDID com aspas/espaços
    /// injetava argumentos nas ferramentas idevice* (parsing de cmdline do
    /// Windows); rejeita tudo o que não é hex/dashes plausível.
    /// </summary>
    internal static bool IsValidUdid(string udid) =>
        Devices.Exec.DeviceValidation.IsValidIosUdid(udid);

    /// <summary>idevicediagnostics.exe bundled ao lado do exe — ponte para a IORegistry.</summary>
    private static string? RunTool(string udid, DeviceCommand command, int timeoutMs = 15000,
        CancellationToken ct = default)
    {
        if (!IsValidUdid(udid)) return null;
        return DeviceExec.CreateDefault().ExecuteAsync(udid, command, timeoutMs, ct)
            .GetAwaiter().GetResult().StandardOutput;
    }

    /// <summary>Leitura instantânea para o ticker — AppleSmartBattery só.</summary>
    public async Task<LiveTelemetry?> ProbeAsync(string udid)
    {
        var gate = LockFor(udid);
        // Scan a correr neste iPhone? O ticker salta em silêncio (1,5 s).
        if (!await gate.WaitAsync(1500)) return null;
        try
        {
            var xml = await Task.Run(() => RunTool(udid, IosCommands.DiagnosticsIoregEntry("AppleSmartBattery"), 8000));
            if (xml is null) return null;
            var io = ParsePlistDict(xml);
            if (io.Count == 0) return null;

            double? volts = Field(io, "Voltage") is { } v
                && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mv)
                ? mv / 1000.0 : null;
            double? tempC = IosDecisions.CelsiusFrom(await Task.Run(() => TemperatureRaw(io,
                () => RunTool(udid, IosCommands.DiagnosticsIoregEntry("AppleSmartBatteryPack"), 8000))));
            int? pct = Field(io, "BatteryCurrentCapacity", "CurrentCapacity") is { } p
                && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lv)
                ? lv : null;
            var mA = (int?)BatteryCurrent(io);
            bool? charging = Field(io, "IsCharging") is { } ch ? Truthy(ch) : null;
            double? negW = Field(io, "AdapterDetails.Watts") is { } w
                && int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wv) && wv > 0
                ? wv : null;
            return new LiveTelemetry(mA, volts, tempC, pct, charging, negW);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Uma leitura nova para o assistente: «bateria» (menos de 1 s) ou «falhas» (uns 15 s).
    /// Null quando o iPhone não respondeu.
    /// </summary>
    public async Task<string?> ReadLiveAsync(string udid, string part, CancellationToken ct)
    {
        var gate = LockFor(udid);
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(5), ct)) return null;
        try
        {
            return await Task.Run(() =>
            {
                var r = new DeviceReport { Platform = "ios" };
                if (part == "bateria")
                    return CollectBatteryHealth(r, udid, ct) is { } io ? LiveBatteryText(r, io) : null;
                CollectCrashLogs(r, udid, ct);
                return r.Results.Count == 0 ? null
                    : string.Join('\n', r.Results.Select(x => $"{x.Key}: {x.Value.Value}; {x.Value.Detail}"));
            }, ct);
        }
        finally { gate.Release(); }
    }

    internal static string LiveBatteryText(DeviceReport r, IReadOnlyDictionary<string, string> io)
    {
        List<string> lines = [];
        if (Field(io, "BatteryCurrentCapacity", "CurrentCapacity") is { } level) lines.Add($"nível: {level}%");
        // Um campo em falta não é um «não»: a IA concluía que o cabo estava fora.
        string YesNo(string key) => Field(io, key) is { } v ? Truthy(v) ? "sim" : "não" : "sem leitura";
        var plugged = Truthy(Field(io, "ExternalConnected"));
        lines.Add("a receber energia: " + YesNo("ExternalConnected"));
        lines.Add("diz que está a carregar: " + YesNo("IsCharging"));
        if (plugged && Field(io, "PowerTelemetryData.SystemCurrentIn") is { } input)
            lines.Add($"entrada medida: {input} mA");
        if (plugged && Field(io, "AdapterDetails.Current") is { } offered)
            lines.Add($"máximo que a porta oferece: {offered} mA");
        lines.AddRange(r.Results.Where(x => x.Key is not ("battery.serial" or "battery.mfg" or "battery.charger"))
            .Select(x => $"{x.Key}: {x.Value.Value}"));
        lines.Add("Os valores mudam a cada 20 segundos: para comparar, espera 30.");
        if (plugged)
            lines.Add("A energia vem deste computador: isto mede o cabo e a entrada do iPhone, e não o carregador da pessoa. "
                + "Uma porta do computador dá pouco: o nível pode descer com o cabo ligado sem haver avaria.");
        return string.Join('\n', lines);
    }

    /// <summary>
    /// No iOS 27 o InstantAmperage ficou parado em 2800 mA com a bateria a descer; a média
    /// (Amperage) a zero denuncia-o. Sem a média não há como confirmar, e não se mostra corrente.
    /// </summary>
    internal static long? BatteryCurrent(IReadOnlyDictionary<string, string> io) =>
        Field(io, "Amperage") is { Length: > 0 } and not "0" && Field(io, "InstantAmperage") is { } a
        && long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mA) ? Math.Abs(mA) : null;

    /// <summary>Sub-dicts cujos escalares também queremos, com prefixo.</summary>
    private static readonly string[] NestedDicts = ["AdapterDetails", "BatteryData", "PowerTelemetryData"];

    /// <summary>
    /// Lê um plist de ioreg/MobileGestalt sem deixar a telemetria de carga
    /// (ChargerData, DeadBatteryBootData, AppleRawAdapterDetails, ...) pisar os
    /// valores da célula: escalares do dict principal ficam sem prefixo, e só
    /// os sub-dicts de que precisamos ficam também acessíveis com prefixo
    /// (é de BatteryData que saem as capacidades e de AdapterDetails os watts).
    /// </summary>
    internal static Dictionary<string, string> ParsePlistDict(string xml)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        // idevicediagnostics imprime o "usage" em stdout com exit 0 quando os
        // argumentos falham — sem esta guarda entrava como plist vazio e o
        // coletor saltava a bateria em silêncio.
        if (string.IsNullOrWhiteSpace(xml) || !xml.Contains("<plist", StringComparison.Ordinal))
            return dict;
        try
        {
            var root = XDocument.Parse(xml).Descendants("dict").FirstOrDefault();
            if (root is null) return dict;

            // ioregentry embrulha a entrada num dict contentor (IORegistry).
            var main = root;
            var top = root.Elements().ToList();
            if (top.Count == 2 && top[0].Name.LocalName == "key" && top[1].Name.LocalName == "dict")
                main = top[1];

            foreach (var (key, value) in Pairs(main))
            {
                if (value.Name.LocalName is "dict" or "array") continue;
                dict[key] = Scalar(value);
            }

            foreach (var sub in NestedDicts)
            {
                foreach (var (key, value) in Pairs(main))
                {
                    if (key != sub || value.Name.LocalName != "dict") continue;
                    foreach (var (k, v) in Pairs(value))
                    {
                        if (v.Name.LocalName is "dict" or "array") continue;
                        dict[$"{sub}.{k}"] = Scalar(v);
                    }
                }
            }
        }
        catch { }
        return dict;
    }

    internal static IEnumerable<(string Key, XElement Value)> Pairs(XElement dict)
    {
        var nodes = dict.Elements().ToList();
        for (var i = 0; i + 1 < nodes.Count; i += 2)
        {
            if (nodes[i].Name.LocalName != "key") break;
            yield return (nodes[i].Value, nodes[i + 1]);
        }
    }

    internal static string Scalar(XElement v) =>
        v.Name.LocalName is "true" or "false" ? v.Name.LocalName : v.Value;

    /// <summary>Primeiro valor não vazio entre vários nomes (topo e prefixado).</summary>
    /// <summary>
    /// panic-full com "no successful checkins from thermalmonitord" é o
    /// padrão clássico de flex de carga / sensor térmico mal assente.
    /// </summary>
    internal const string ThermalPanicHint =
        "panic de thermalmonitord — verificar flex de carga e sensor térmico (padrão de bancada Apple)";

    internal static bool IsThermalPanic(string panicText) =>
        panicText.Contains("no successful checkins from thermalmonitord", StringComparison.OrdinalIgnoreCase);

    private static string? Field(IReadOnlyDictionary<string, string> io, params string[] keys)
    {
        foreach (var k in keys)
            if (io.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }

    private static bool Truthy(string? v) => v is "true" or "1";

    /// <summary>
    /// Temperatura crua: "Temperature" (centésimos de °C) ou "AverageBattSkinTemp"
    /// (já em °C) no AppleSmartBattery. No iOS 27 saiu daí e só existe em
    /// AppleSmartBatteryPack → BatteryData; essa entrada só se lê quando falta.
    /// </summary>
    internal static string? TemperatureRaw(IReadOnlyDictionary<string, string> io, Func<string?> readPack)
    {
        var raw = Field(io, "Temperature", "AverageBattSkinTemp");
        if (IosDecisions.CelsiusFrom(raw) is not null) return raw;
        return readPack() is { } xml
            ? Field(ParsePlistDict(xml), "Temperature", "BatteryData.Temperature")
            : null;
    }

    private static Dictionary<string, string>? CollectBatteryHealth(DeviceReport r, string udid, CancellationToken ct)
    {
        var xml = RunTool(udid, IosCommands.DiagnosticsIoregEntry("AppleSmartBattery"), 15000, ct);
        if (xml is null) return null;
        var io = ParsePlistDict(xml);
        if (io.Count == 0) return null;

        if (Field(io, "CycleCount", "BatteryData.CycleCount") is { } cycles
            && int.TryParse(cycles, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c))
            r.Set("battery.cycles", c >= 800 ? "warn" : "info",
                c.ToString(CultureInfo.InvariantCulture),
                "a Apple garante ≥80% de capacidade até ~500–1000 ciclos conforme o modelo");

        // Capacidade real vs design — as duas vivem em BatteryData, não no topo.
        var maxCap = Field(io, "NominalChargeCapacity", "BatteryData.NominalChargeCapacity",
            "AppleRawMaxCapacity", "BatteryData.AppleRawMaxCapacity");
        var design = Field(io, "DesignCapacity", "BatteryData.DesignCapacity");
        if (int.TryParse(maxCap, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max)
            && int.TryParse(design, NumberStyles.Integer, CultureInfo.InvariantCulture, out var des)
            && IosDecisions.Capacity(max, des) is { } cap)
            r.Set("battery.capacity", cap.Status, cap.Value, cap.Note);

        // O 0 de DeadBatteryBootData não entra — 0 significa ausência de leitura.
        if (IosDecisions.TemperatureFrom(TemperatureRaw(io,
                () => RunTool(udid, IosCommands.DiagnosticsIoregEntry("AppleSmartBatteryPack"), 15000, ct))) is { } temp)
            r.Set("battery.temp", temp.Status, temp.Value, temp.Note);

        if (Field(io, "Voltage") is { } volt
            && int.TryParse(volt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mV))
            r.Set("battery.voltage", "info", $"{mV} mV");

        if (BatteryCurrent(io) is { } mA)
        {
            // IsCharging do topo já não é pisado pelo ChargerData.
            bool? charging = Field(io, "IsCharging") is { } ch ? Truthy(ch) : null;
            r.Set("battery.current", "info",
                $"{mA} mA" + (charging is { } on ? on ? " — a carregar" : " — a descarregar" : ""),
                charging is false ? "valor alto a descarregar parado sugere consumo anómalo" : null);
        }

        // Carregador ligado: potência negociada — só existe em AdapterDetails.
        if (int.TryParse(Field(io, "AdapterDetails.Watts"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var w)
            && IosDecisions.ChargerWatts(Truthy(Field(io, "ExternalConnected")), w,
                Field(io, "AdapterDetails.Description")) is { } charger)
            r.Set("battery.charger", charger.Status, charger.Value, charger.Note);

        if (Field(io, "Serial") is { Length: > 0 } batSerial)
            r.Set("battery.serial", "info", batSerial,
                "série da célula — compara com o histórico para detetar bateria trocada");

        if (Field(io, "ManufactureDate") is { Length: > 0 } mfg)
            r.Set("battery.mfg", "info", mfg, "data de fabrico da bateria");
        return io;
    }

    /// <summary>MobileGestalt via idevicediagnostics — specs que o lockdownd não expõe.</summary>
    private void CollectGestalt(DeviceReport r, string udid, CancellationToken ct)
    {
        var xml = RunTool(udid,
            IosCommands.DiagnosticsMobileGestalt(
                ["RegulatoryModelNumber", "ModelNumber", "DeviceColor", "DeviceEnclosureColor",
                 "RegionInfo", "BluetoothAddress", "MainScreenHeight", "MainScreenWidth",
                 "MainScreenScale", "TelephonyCapability"]),
            15000, ct);
        if (xml is null) return;
        var mg = ParsePlistDict(xml);
        if (mg.Count == 0) return;

        ApplySpecs(r, key => mg.GetValueOrDefault(key));

        if (mg.TryGetValue("MainScreenHeight", out var sh) && mg.TryGetValue("MainScreenWidth", out var sw)
            && mg.TryGetValue("MainScreenScale", out var scale))
            r.Set("screen.specs", "info", $"{sw}×{sh} pt @{scale}x",
                "resolução lógica do ecrã — refere o modelo no iFixit");
    }

    /// <summary>Specs que tanto o lockdownd como o MobileGestalt dão, com as mesmas chaves.</summary>
    internal static void ApplySpecs(DeviceReport r, Func<string, string?> read)
    {
        if (read("RegulatoryModelNumber") is { Length: > 0 } regModel)
            r.Set("identity.regmodel", "info", regModel, "modelo regulatório (A-num) — garante a peça certa");

        if (read("ModelNumber") is { Length: > 0 } partNo)
            r.Set("identity.partno", "info", partNo,
                "part number Apple — codifica capacidade, cor e região do aparelho");

        if (read("RegionInfo") is { Length: > 0 } region)
            r.Set("identity.region", "info", region, "região de venda — afeta garantia e bandas");

        var color = read("DeviceColor") ?? read("DeviceEnclosureColor");
        if (!string.IsNullOrWhiteSpace(color))
            r.Set("identity.color", "info", color);

        if (read("BluetoothAddress") is { Length: > 0 } bt)
            r.Set("device.bluetooth", "info", bt);

        if (read("TelephonyCapability") is { } telephony)
            r.Set("device.telephony", "info",
                telephony == "true" ? "SIM/móvel" : "Wi-Fi only (iPad)");
    }

    /// <summary>
    /// idevicecrashreport -e -k: copia os logs para uma pasta temp sem apagar
    /// nada no telefone do cliente. panic-full (bug_type 210) = kernel panic —
    /// o panicString costuma nomear o componente de hardware a falhar.
    /// </summary>
    private void CollectCrashLogs(DeviceReport r, string udid, CancellationToken ct)
    {
        if (!IsValidUdid(udid)) return;
        var dir = Path.Combine(Path.GetTempPath(), $"oficinadiag-crash-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            var copied = DeviceExec.CreateDefault()
                .ExecuteAsync(udid, IosCommands.CrashReportCopy(dir), 25_000, ct)
                .GetAwaiter().GetResult();
            if (copied.StandardOutput is null)
                return;
            ApplyCrashLogs(r, dir, copied.ExitOk);
        }
        catch { }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static readonly Regex LogDate = new(@"20\d{2}-\d{2}-\d{2}[-_]\d{6}", RegexOptions.Compiled);

    private enum CrashLog { Other, Panic, Memory, App }

    /// <summary>
    /// O iPhone guarda centenas de .ips de estatística ao lado das falhas: só o bug_type os
    /// distingue (210 kernel, 298 memória, 309 e 109 aplicações).
    /// </summary>
    private static CrashLog KindOf(string file)
    {
        var name = Path.GetFileName(file);
        if (name.StartsWith("panic", StringComparison.OrdinalIgnoreCase)) return CrashLog.Panic;
        if (name.Contains("jetsam", StringComparison.OrdinalIgnoreCase)) return CrashLog.Memory;
        try
        {
            using var sr = new StreamReader(file);
            var head = new char[1000];
            return Regex.Match(new string(head, 0, sr.Read(head)), "\"bug_type\"\\s*:\\s*\"?(\\d+)").Groups[1].Value switch
            {
                "210" => CrashLog.Panic,
                "298" => CrashLog.Memory,
                "309" or "109" => CrashLog.App,
                _ => CrashLog.Other,
            };
        }
        catch (IOException) { return CrashLog.Other; }
    }

    internal static void ApplyCrashLogs(DeviceReport r, string dir, bool complete)
    {
        // A data do ficheiro é a da cópia: a da falha está no nome.
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => (Path: f, Kind: KindOf(f))).Where(f => f.Kind != CrashLog.Other)
            .OrderByDescending(f => f.Kind == CrashLog.Panic)
            .ThenByDescending(f => LogDate.Match(Path.GetFileName(f.Path)).Value, StringComparer.Ordinal)
            .ToList();
        // Uma cópia interrompida só prova o que trouxe, nunca que não há falhas.
        if (!complete && files.Count == 0) return;
        var partial = complete ? "" : "; a cópia parou a meio, a lista pode estar incompleta";
        if (files.Count == 0)
        {
            r.Set("logs.panics", "pass", "0", "sem panic/crash logs no dispositivo");
            return;
        }

        // A amostra limita apenas a leitura do conteúdo. A contagem vem de todos os registos reconhecidos.
        var panics = files.Count(f => f.Kind == CrashLog.Panic);
        var jetsam = files.Count(f => f.Kind == CrashLog.Memory);
        var crashes = files.Count(f => f.Kind == CrashLog.App);
        string? latestPanic = null;
        // Marcador à parte: um thermalmonitord é o MESMO panic, não um segundo.
        var thermalPanic = false;
        var sb = new System.Text.StringBuilder();
        foreach (var (f, kind) in files.Take(60))
        {
            var name = Path.GetFileName(f);
            string text;
            try
            {
                using var sr = new StreamReader(f);
                var buf = new char[50_000];
                text = new string(buf, 0, sr.Read(buf));
            }
            catch { continue; }

            if (kind == CrashLog.Panic)
            {
                var ps = Regex
                    .Match(text, "panicString\"?\\s*[:=]\\s*\"?([^\"\\n]+)")
                    .Groups[1].Value.Trim();
                latestPanic ??= $"{name}: {(ps.Length > 0 ? ps : "panicString não extraído")}";
                // thermalmonitord sem check-ins = flex de carga/sensor
                // térmico solto: sinaliza-se à parte, sem contar como panic extra.
                if (IsThermalPanic(text)) thermalPanic = true;
            }

            if (text.Length > 0 && sb.Length < 14_000)
                sb.AppendLine($"--- {name} ---\n{(text.Length > 600 ? text[..600] : text)}");
        }
        r.LogsText = sb.Length > 0 ? sb.ToString() : null;

        if (complete || panics > 0)
            r.Set("logs.panics", panics == 0 ? "pass" : "warn",
                panics.ToString(),
                panics == 0
                    ? "sem kernel panics"
                    : $"kernel panic recente — possível falha de hardware: {latestPanic ?? "panicString não extraído"}"
                        + (panics > 1 ? $" (+{panics - 1})" : "") + partial);
        // Padrão de bancada Apple: sai salientado à parte, porque aponta
        // para peça (flex/sensor) e não para software.
        if (thermalPanic)
            r.Set("logs.thermal", "warn", "thermalmonitord", ThermalPanicHint);
        if (crashes + jetsam > 0)
            r.Set("logs.crashes", "info", DeviceValueText.IosCrashCountsText(crashes, jetsam),
                "crashes de apps = software; encerramentos por memória não são defeito" + partial);
    }
}
