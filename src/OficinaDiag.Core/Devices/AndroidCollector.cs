using System.Collections.Concurrent;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Devices;

/// <summary>
/// Collects a DeviceReport from an Android phone over USB using the bundled
/// adb.exe. Requires USB debugging enabled on the device.
/// </summary>
public sealed class AndroidCollector
{
    private readonly DeviceExec _exec;
    private readonly bool _securityAudit;
    private readonly bool _bugreportConsent;
    private readonly int _scanBudgetMs;
    private readonly AndroidScanControl? _control;
    private readonly IAndroidScanFailureHandler? _failureHandler;
    private readonly TimeProvider _timeProvider;
    private CancellationToken _ct;
    private CancellationToken _stepToken;

    // Medido no A10 real do dono: o bugreport levou 148 s com o aparelho
    // fresco e 165 s passadas horas de uso — o dumpstate cresce com os logs
    // acumulados. 300 s cobrem essa deriva com margem; sem bugreport, 90 s
    // já cobrem vários comandos hostis de 8–15 s. O teto é do SCAN TODO:
    // com bugreport inclui a primeira recolha e a única retry possível.
    internal const int ScanBudgetMs = 90_000;
    internal const int BugreportTimeoutMs = 300_000;
    // O máximo de bugreports consentidos é duas recolhas: a primeira e uma
    // nova tentativa explícita. O teto do scan cobre esse pior caso INTEIRO
    // (2 × 300 s) mais os restantes passos (o orçamento de um scan sem
    // bugreport): um teto mais curto cortava a segunda tentativa a meio e
    // o operador via «tempo limite» sem o teto anunciado ter sido respeitado.
    // Nunca se reinicia um orçamento novo a cada retry.
    internal const int ScanWithBugreportBudgetMs = 2 * BugreportTimeoutMs + ScanBudgetMs;
    internal const int BugreportMaxAttempts = 2;

    /// <param name="securityAudit">
    /// Falso no scan gratuito: a auditoria de segurança das apps é Pro
    /// (decisão do dono) e sem ela o scan poupa os dumpsys extra.
    /// </param>
    /// <param name="bugreportConsent">
    /// Consentimento explícito do operador para recolher o `adb bugreport`
    /// — contém dados pessoais do dono do telefone. Sem ele, as contagens
    /// profundas de crashes não correm (o dropbox/logcat sem dados
    /// pessoais continuam). Da contagem saem só tipos e quantidades.
    /// </param>
    public AndroidCollector(string adbPath, bool securityAudit = true, bool bugreportConsent = false,
        AndroidScanControl? control = null, IAndroidScanFailureHandler? failureHandler = null)
        : this(new DeviceExec(adbPath), securityAudit, bugreportConsent, null, control, failureHandler) { }

    internal AndroidCollector(DeviceExec exec, bool securityAudit = true, bool bugreportConsent = false,
        int? scanBudgetMs = null, AndroidScanControl? control = null,
        IAndroidScanFailureHandler? failureHandler = null, TimeProvider? timeProvider = null)
    {
        _exec = exec;
        _securityAudit = securityAudit;
        _bugreportConsent = bugreportConsent;
        _control = control;
        _failureHandler = failureHandler;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _scanBudgetMs = scanBudgetMs ?? (bugreportConsent
            ? ScanWithBugreportBudgetMs
            : ScanBudgetMs);
    }

    private async Task<string?> AdbAsync(string serial, DeviceCommand command, int timeoutMs = 8000,
        bool allowPartial = false)
    {
        var activeToken = _stepToken == CancellationToken.None ? _ct : _stepToken;
        var result = await _exec.ExecuteAsync(serial, command, timeoutMs, activeToken);
        // O scan antigo propagava o cancelamento; uma recolha cancelada não
        // pode fingir uma leitura vazia e gravar checks skipped. Em passo o
        // token próprio ganha — é ele que transporta «saltar só este passo».
        activeToken.ThrowIfCancellationRequested();
        return ReadableOutput(result, allowPartial);
    }

    /// <summary>
    /// A saída só conta quando o comando acabou bem. Com erro, tempo esgotado
    /// ou um serviço que não respondeu, o texto vem vazio ou a meio, e lê-lo
    /// como resposta dava «sem gestão remota» sem se ter lido nada.
    /// <paramref name="allowPartial"/> é para ciclos em que cada linha vale
    /// por si e o código de saída é só o do último ficheiro.
    /// </summary>
    internal static string? ReadableOutput(DeviceExecResult result, bool allowPartial = false)
    {
        if (!result.Completed || (!allowPartial && result.ExitCode != 0)) return null;
        return result.StandardOutput is { } output && !DumpTimeout.IsMatch(output) ? output : null;
    }

    /// <summary>O dumpsys sai com código 0 mesmo quando o serviço não respondeu a tempo.</summary>
    private static readonly Regex DumpTimeout = new(
        @"\*\*\* SERVICE '[^']*' DUMP TIMEOUT", RegexOptions.Compiled);

    /// <summary>
    /// Todas as props do Android numa só chamada: `getprop` sem argumentos
    /// imprime `[chave]: [valor]` para cada prop — ~20 roundtrips adb viram 1.
    /// Props inexistentes ou vazias ficam fora do dicionário (→ null, nunca
    /// "" — um "" a jusante virava check `warn` sem valor).
    /// </summary>
    private async Task<Dictionary<string, string>> PropsAsync(string serial)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        var dump = await AdbAsync(serial, AdbCommands.GetProp());
        foreach (var line in (dump ?? "").Split('\n'))
        {
            var m = Regex.Match(line.Trim(), @"^\[([^\]]+)\]: \[(.*)\]$");
            if (m.Success && m.Groups[2].Value.Trim().Length > 0)
                props.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
        }
        return props;
    }

    /// <summary>Grupo 1 do regex, ou null quando não casa — "" nunca é dado.</summary>
    private static string? Match(string? text, string pattern)
    {
        if (text is null) return null;
        var m = Regex.Match(text, pattern);
        if (!m.Success) return null;
        var v = m.Groups[1].Value.Trim();
        return v.Length == 0 ? null : v;
    }

    /// <summary>
    /// `service call iphonesubinfo` devolve um Parcel com o IMEI em ASCII
    /// intercalado com nulos — extrai os dígitos das colunas '....'.
    /// </summary>
    internal static string? ParseImei(string? parcel)
    {
        if (parcel is null) return null;
        var digits = string.Concat(
            Regex.Matches(parcel, @"'([^']*)'")
                .Select(m => new string(m.Groups[1].Value.Where(char.IsDigit).ToArray())));
        return digits.Length is >= 15 and <= 17 ? digits[..15] : null;
    }

    public async Task<DeviceReport> CollectAsync(string serial, CancellationToken ct = default,
        IProgress<AndroidScanProgress>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        // O orçamento é o relógio do TimeProvider — em produção o do sistema;
        // em testes um tempo falso que só avança quando a prova manda, o que
        // torna o esgotamento determinístico em vez de uma corrida de relógio.
        // O construtor com TimeProvider (não um timer manual) é o que garante
        // que o callback nunca dispara sobre um CTS já libertado — a gestão
        // do timer fica dentro da vida do próprio CTS, como no CancelAfter.
        using var budgetClock = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(_scanBudgetMs), _timeProvider);
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct, budgetClock.Token);
        _ct = budgetCts.Token;
        try
        {
            return await CollectCoreAsync(serial, progress, ct, budgetCts);
        }
        finally
        {
            _ct = CancellationToken.None;
        }
    }

    private async Task<DeviceReport> CollectCoreAsync(string serial,
        IProgress<AndroidScanProgress>? progress, CancellationToken operatorToken,
        CancellationTokenSource budgetCts)
    {
        var r = new DeviceReport { Platform = "android" };
        r.Device.Serial = serial;

        // Passos grandes e compreensíveis — o operador não precisa de saber
        // que um `dumpsys` correu; precisa de ver que a recolha avança.
        var plannedSteps = PlanSteps(_securityAudit, _bugreportConsent).ToList();
        var totalSteps = plannedSteps.Count;
        var completedSteps = new HashSet<string>(StringComparer.Ordinal);
        // Passos que correram até ao fim mas não produziram o resultado
        // consentido (ex.: bugreport cortado pelo prazo) — o scan não pode
        // sair como «completo» quando o operador fica sem o que autorizou.
        var degradedSteps = new HashSet<string>(StringComparer.Ordinal);
        var stepNumber = 0;
        async Task<bool> RunStepAsync(string id, Func<Task> work)
        {
            stepNumber++;
            progress?.Report(new AndroidScanProgress(id, stepNumber, totalSteps));
            using var scope = _control?.OpenStep(_ct);
            var previousToken = _stepToken;
            _stepToken = scope?.Token ?? _ct;
            try
            {
                await work();
                completedSteps.Add(id);
                return true;
            }
            catch (ScanStepSkippedByOperatorException)
            {
                // Uma corrida de cancelamento do scan inteiro nunca vira um
                // salto de passo bem-sucedido — o cancelamento continua a mandar.
                if (_ct.IsCancellationRequested) throw new OperationCanceledException(_ct);
                degradedSteps.Add(id);
                progress?.Report(new AndroidScanProgress(id, stepNumber, totalSteps,
                    AndroidScanStepEvent.Skipped));
                return false;
            }
            catch (OperationCanceledException) when (scope?.SkipRequested == true
                && !_ct.IsCancellationRequested)
            {
                degradedSteps.Add(id);
                progress?.Report(new AndroidScanProgress(id, stepNumber, totalSteps,
                    AndroidScanStepEvent.Skipped));
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Uma exceção inesperada num passo não pode deitar fora a
                // recolha inteira nem passar em silêncio: o passo degrada-se
                // com evento de falha e o relatório sai «incompleto» a nomeá-lo
                // — nunca «completo» com um passo que rebentou a meio.
                degradedSteps.Add(id);
                progress?.Report(new AndroidScanProgress(id, stepNumber, totalSteps,
                    AndroidScanStepEvent.Failed, Error: ex.GetType().Name));
                return false;
            }
            finally
            {
                _stepToken = previousToken;
            }
        }
        async Task<(bool completed, T? value)> RunValueStepAsync<T>(string id, Func<Task<T>> work)
        {
            T? value = default;
            var completed = await RunStepAsync(id, async () => value = await work());
            return (completed, value);
        }

        try
        {
            var (identityCompleted, identityProps) = await RunValueStepAsync(
                "identity", () => CollectIdentityAsync(r, serial));
            // Saltar a identidade é uma escolha explícita do operador: os
            // passos seguintes continuam com props vazios e o relatório diz
            // honestamente que a recolha ficou limitada. O booleano evita
            // confundir esse salto com uma leitura real que veio vazia.
            var props = identityCompleted && identityProps is not null
                ? identityProps
                : new Dictionary<string, string>(StringComparer.Ordinal);
            if (DeviceNames.Full(r.Device) is { Length: > 0 } detectedName)
                progress?.Report(new AndroidScanProgress("identity", 1, totalSteps,
                    AndroidScanStepEvent.Updated, DeviceName: detectedName));
            await RunStepAsync("security", () => CollectSecurityAsync(r, serial, props));

            // Auditoria de segurança das apps (pacote Pro): origem dos installs,
            // permissões sensíveis, acessibilidade, verificação de pacotes.
            if (_securityAudit)
                await RunStepAsync("apps", async () =>
                {
                    // Também quando o passo é saltado ou falha a meio: o que já foi lido fica no relatório.
                    try { await CollectAppAuditAsync(r, serial); }
                    finally { SpywareList.HideNames(r); }
                });

            await RunStepAsync("battery", () => CollectBatteryAsync(r, serial));
            await RunStepAsync("hardware", () => CollectHardwareAsync(r, serial));

            // Logs de crash/ANR — o buffer -b crash do logcat guarda falhas de apps;
            // o dropbox acumula crashes/ANRs/WTFs contados por tag. São quase sempre
            // software (informativo) — falhas repetidas de componentes de sistema
            // é que sugerem hardware.
            await RunStepAsync("logs", () => CollectLogsAsync(r, serial));

            // Um bugreport que estourou o prazo ou falhou correu o passo mas
            // não produziu contagens — não pode contar como concluído, senão
            // o sumário do scan cortado escondia o que faltou recolher.
            if (_bugreportConsent)
            {
                var produced = false;
                await RunStepAsync("bugreport", async () =>
                    produced = await CollectBugreportCountsAsync(r, serial,
                        progress, stepNumber, totalSteps));
                if (!produced && !degradedSteps.Contains("bugreport"))
                    degradedSteps.Add("bugreport");
            }
        }
        catch (OperationCanceledException) when (budgetCts.IsCancellationRequested
            && !operatorToken.IsCancellationRequested)
        {
            // Orçamento do scan, não cancelamento do operador: devolver o que
            // já foi lido e nomear o que ficou por recolher. Nunca um relatório
            // «completo» nem uma exceção que deita fora dados úteis.
            var missing = plannedSteps
                .Where(step => !completedSteps.Contains(step))
                .Select(ScanStepLabelPt)
                .ToArray();
            if (missing.Length > 0)
                r.Set("scan", "warn", "incompleto",
                    $"tempo limite da recolha ({_scanBudgetMs / 1000} s) — não foi possível concluir: " +
                    string.Join(", ", missing));
            else if (r.Device.Model is null && r.Device.Brand is null && r.Device.OsVersion is null)
                r.Set("scan", "fail", "sem resposta",
                    "o aparelho não respondeu ao adb — verifica a autorização USB no telemóvel");
            else
                // Todos os passos constam como concluídos mas a recolha foi
                // interrompida pelo orçamento — um scan cortado nunca sai
                // como «completo», mesmo que o corte tenha sido na finalização.
                r.Set("scan", "warn", "incompleto",
                    $"tempo limite da recolha ({_scanBudgetMs / 1000} s) — recolha interrompida na finalização");
            return r;
        }

        // Se nem modelo nem OS vieram, o aparelho não respondeu (unauthorized,
        // adb morto, driver) — reportar "completo" aqui escondia uma recolha vazia.
        if (degradedSteps.Count > 0)
            // Um passo saltado pelo operador nunca pode ser reclassificado
            // como «sem resposta»: o aparelho pode até ter respondido aos
            // passos seguintes, mas a cobertura ficou incompleta por escolha
            // explícita e é isso que o relatório tem de dizer.
            r.Set("scan", "warn", "incompleto",
                "recolha concluída com limitações — sem resultado: " +
                string.Join(", ", degradedSteps.Select(ScanStepLabelPt)));
        else if (r.Device.Model is null && r.Device.Brand is null && r.Device.OsVersion is null)
            r.Set("scan", "fail", "sem resposta",
                "o aparelho não respondeu ao adb — verifica a autorização USB no telemóvel");
        else
            r.Set("scan", "pass", "completo",
                $"Recolha via ADB em {(DeviceNames.Full(r.Device) is { Length: > 0 } scanDeviceName ? scanDeviceName : "dispositivo")}");
        return r;
    }


    /// <summary>Passos visíveis do scan — partilhados pelo coletor e pela UI.</summary>
    public static IReadOnlyList<string> PlanSteps(bool securityAudit, bool bugreportConsent)
    {
        var steps = new List<string> { "identity", "security" };
        if (securityAudit) steps.Add("apps");
        steps.Add("battery");
        steps.Add("hardware");
        steps.Add("logs");
        if (bugreportConsent) steps.Add("bugreport");
        return steps;
    }

    private static string ScanStepLabelPt(string step) => step switch
    {
        "identity" => "identidade e sistema",
        "security" => "segurança e bloqueios",
        "apps" => "apps e permissões",
        "battery" => "bateria",
        "hardware" => "armazenamento, memória e sensores",
        "logs" => "registos de crashes",
        "bugreport" => "contagens do bugreport",
        _ => step,
    };

    /// <summary>
    /// Interpreta o probe do dumpstate. A propriedade é a fonte principal; o
    /// ps é fallback porque há builds em que o serviço fica órfão depois de
    /// init já ter perdido o estado «running».
    /// </summary>
    internal static bool ParseDumpstateRunning(string? output)
    {
        if (output is null) return false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line == "running=1") return true;
            if ((line.StartsWith("svcz=", StringComparison.Ordinal)
                    || line.StartsWith("svc=", StringComparison.Ordinal))
                && line.Split('=', 2)[^1] is "running" or "restarting" or "stopping")
                return true;
            if (line.Contains("dumpstate -S", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// true/false = estado lido com confiança; null = NÃO SE SABE — o probe
    /// falhou ou saiu vazio. Desconhecido nunca pode valer «slot livre»:
    /// era assim que um dumpstate órfão passava e o bugreport morria com
    /// «Previous sys dump ... is running» outra vez.
    /// </summary>
    private async Task<bool?> DumpstateRunningAsync(string serial, CancellationToken ct)
    {
        try
        {
            var probe = await _exec.ExecuteAsync(serial, AdbCommands.ProbeDumpstate(), 2000, ct);
            // Sem stdout o comando falhou (timeout, adb morto, shell em erro) —
            // e uma saída vazia de um getprop/ps que devolve sempre algo é
            // falha disfarçada, não «não está a correr».
            if (string.IsNullOrWhiteSpace(probe.StandardOutput)) return null;
            return ParseDumpstateRunning(probe.StandardOutput);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>
    /// Pára um dumpstate órfão e espera pouco tempo pela saída. Usa
    /// CancellationToken.None de propósito: é precisamente no cancelamento do
    /// operador que esta limpeza tem de correr até ao fim.
    /// </summary>
    private async Task<bool> StopDumpstateAndWaitAsync(string serial, CancellationToken ct = default)
    {
        try
        {
            await _exec.ExecuteAsync(serial, AdbCommands.StopDumpstate(), 3000,
                ct == default ? CancellationToken.None : ct);
            for (var i = 0; i < 5; i++)
            {
                // Só o false confiante confirma a saída — null (desconhecido)
                // não pode contar como «parado», senão a limpeza mentia.
                if (await DumpstateRunningAsync(serial, ct == default ? CancellationToken.None : ct) == false) return true;
                await Task.Delay(150, ct == default ? CancellationToken.None : ct);
            }
        }
        catch (OperationCanceledException) { /* o teto da limpeza chegou — devolve false honesto */ }
        catch { /* limpeza melhor-esforço — o relatório honesto fala por si */ }
        return false;
    }

    /// <summary>Veredito de posse do slot de bugreport — ver comentário em FreeBugreportSlotAsync.</summary>
    internal enum BugreportSlotVerdict { NoMarkers, OwnOrphan, BusyOther }

    private static string BugreportDirPath =>
        Path.Combine(Path.GetTempPath(), "oficinadiag-bugreport");

    private static string SanitizeSerial(string serial)
    {
        var chars = serial.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }

    /// <summary>
    /// Marcador de posse: a app grava `slot-<serial>-<pid>.active` antes de
    /// ocupar o slot e apaga-o na limpeza. É a única forma de distinguir um
    /// dumpstate órfão DESTA aplicação (o adb morreu mas o serviço Android
    /// continuou) de uma recolha alheia — `adb bugreport` manual ou outra
    /// instância viva da app — que não é nossa para interromper.
    /// </summary>
    internal static string BugreportMarkerPath(string serial, int pid) =>
        Path.Combine(BugreportDirPath, $"slot-{SanitizeSerial(serial)}-{pid}.active");

    /// <summary>
    /// Classifica os marcadores existentes para um serial. BusyOther quando
    /// algum pid vivo de OUTRA instância tem o slot; OwnOrphan quando só há
    /// marcadores de processos mortos (ou do próprio — uma recolha anterior
    /// interrompida neste processo sem finally limpo); NoMarkers quando não
    /// há prova de posse da aplicação — o dumpstate ativo é alheio.
    /// </summary>
    internal static BugreportSlotVerdict ClassifyBugreportMarkers(
        IEnumerable<string> markerFiles, int ourPid, Func<int, bool> pidAlive)
    {
        var sawOrphan = false;
        foreach (var file in markerFiles)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var dash = name.LastIndexOf('-');
            if (dash < 0 || !int.TryParse(name[(dash + 1)..], out var pid)) continue;
            if (pid == ourPid || !pidAlive(pid)) sawOrphan = true;
            else return BugreportSlotVerdict.BusyOther;   // instância viva — busy ganha sempre
        }
        return sawOrphan ? BugreportSlotVerdict.OwnOrphan : BugreportSlotVerdict.NoMarkers;
    }

    private IEnumerable<string> BugreportMarkersFor(string serial)
    {
        try
        {
            return Directory.Exists(BugreportDirPath)
                ? Directory.GetFiles(BugreportDirPath, $"slot-{SanitizeSerial(serial)}-*.active")
                : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    private static bool PidAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    /// <summary>
    /// Liberta o único slot de bugreport do Android antes de o ocupar —
    /// mas só de um órfão confirmado da própria aplicação. Uma recolha
    /// alheia em curso (manual ou de outra instância viva) não é interrompida:
    /// o relatório fica honestamente ocupado em vez de roubar o serviço.
    /// E um probe em falha nunca vale «slot livre» — desconhecido não é não.
    /// </summary>
    private async Task<(bool free, string? busyNote)> FreeBugreportSlotAsync(string serial)
    {
        var running = await DumpstateRunningAsync(serial, _ct);
        if (running is null)
            return (false, "não foi possível verificar o estado do dumpstate no aparelho");
        if (running == false) return (true, null);
        var verdict = ClassifyBugreportMarkers(
            BugreportMarkersFor(serial), Environment.ProcessId, PidAlive);
        if (verdict != BugreportSlotVerdict.OwnOrphan)
            return (false, "outra recolha de bugreport em curso no aparelho");
        // Órfão confirmado: termina o serviço e SÓ DEPOIS limpa os marcadores
        // mortos. Na ordem inversa, morrer (ou falhar o stop) a meio deixava
        // o dumpstate vivo sem prova de posse — o scan seguinte classificava-o
        // como alheio e o slot ficava ocupado para sempre.
        if (!await StopDumpstateAndWaitAsync(serial))
            return (false, "há um dumpstate que não foi possível terminar");
        foreach (var stale in BugreportMarkersFor(serial))
            try { File.Delete(stale); } catch { }
        return (true, null);
    }

    /// <summary>Melhor-esforço depois de sucesso, falha, timeout ou cancelamento.
    /// Teto total próprio: o cancelamento é a operação que o operador espera
    /// ser imediata e, sem ele, uma limpeza contra um aparelho lento ou já
    /// desligado podia somar ~15 s de UI presa em «a cancelar». E o alcance é
    /// só o nosso slot — ver o marcador de posse dentro.</summary>
    private async Task<bool> CleanupBugreportSlotAsync(string serial)
    {
        try
        {
            // Só se mexe no serviço quando fomos nós a ocupar o slot (o
            // marcador existe) — parar aqui um dumpstate alheio teria o
            // mesmo roubo que se evita à entrada. Sem marcador não há nada
            // nosso para limpar: livre por definição.
            var marker = BugreportMarkerPath(serial, Environment.ProcessId);
            if (!File.Exists(marker)) return true;
            using var teto = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            // Desconhecido (null) também tenta parar: parar um dumpstate que
            // não existe é inócuo; não parar um que existe deixa o slot preso.
            if (await DumpstateRunningAsync(serial, teto.Token) != false)
                await StopDumpstateAndWaitAsync(serial, teto.Token);
            // Confirmação final: só se reporta livre quando a sonda o prova.
            return await DumpstateRunningAsync(serial, teto.Token) == false;
        }
        catch { /* a limpeza não pode substituir o resultado do scan por uma exceção */ }
        return false;
    }

    private async Task<Dictionary<string, string>> CollectIdentityAsync(DeviceReport r, string serial)
    {
        var props = await PropsAsync(serial);
        string? Prop(string name) => props.TryGetValue(name, out var v) ? v : null;
        r.Device.Brand = Prop("ro.product.brand");
        r.Device.Model = Prop("ro.product.model");
        r.Device.Os = "Android";
        r.Device.OsVersion = Prop("ro.build.version.release");

        // Nome comercial — prop de marketing do fabricante, senão tabela de códigos
        foreach (var prop in ModelNameTable.MarketingProps)
        {
            var name = ModelNameTable.Clean(Prop(prop), r.Device.Model);
            if (name is not null) { r.Device.MarketingName = name; break; }
        }
        r.Device.MarketingName ??= ModelNameTable.Lookup(r.Device.Model);

        r.Set("identity.model", "info",
            DeviceNames.Full(r.Device) is { Length: > 0 } displayName ? displayName : r.Device.Model,
            r.Device.MarketingName is not null
                ? $"código: {r.Device.Model}"
                : "modelo por código — sem nome comercial conhecido");
        r.Set("identity.serial", "info", serial);
        r.Set("os.version", "info", $"{r.Device.Os} {r.Device.OsVersion}",
            $"SDK {Prop("ro.build.version.sdk")}, patch {Prop("ro.build.version.security_patch")}");
        // Props ausentes não viram linha em branco no relatório.
        if (Prop("ro.build.fingerprint") is { } fingerprint)
            r.Set("identity.fingerprint", "info", fingerprint,
                "build exata do firmware — útil para confirmar stock vs ROM modificado");
        if (Prop("gsm.version.baseband") is { } baseband)
            r.Set("device.baseband", "info", baseband, "firmware do modem — afeta rede/SIM");

        if (AndroidDecisions.Sim(Prop("gsm.sim.state"), Prop("gsm.operator.alpha")) is { } sim)
            r.Set("device.sim", sim.Status, sim.Value, sim.Note);

        return props;
    }

    private async Task<IReadOnlyList<string>?> ScreenReadersAsync(DeviceReport r, string serial)
    {
        var services = AndroidSecurityAudit.ParseAccessibilityServices(
            await AdbAsync(serial, AdbCommands.SettingsGet("secure", "enabled_accessibility_services")));
        var installed = AndroidSecurityAudit.ParseUserPackages(
            await AdbAsync(serial, AdbCommands.ListPackages(userOnly: true, userZero: false), 15000));
        if (services is null || installed is null) return null;
        return services.Select(s => s.Package).Distinct()
            .Where(p => installed.Any(a => a.Package == p) && r.WatchApps?.Any(w => w.Package == p) != true)
            .ToList();
    }

    private async Task CollectWatchAsync(DeviceReport r, string serial)
    {
        r.WatchApps = SpywareList.Find(await AdbAsync(serial, AdbCommands.ListPackages(userZero: false), 15000));
        if (r.WatchApps is not null)
        {
            // Uns 0,2 s por app. Uma resposta cortada ainda serve para acusar, nunca para ilibar.
            var (signers, complete) = InstalledSigners.Parse(
                await AdbAsync(serial, AdbCommands.ReadSideloadedSigners(), 30000, allowPartial: true));
            r.WatchApps = SpywareList.AddBySigner(r.WatchApps, signers);
            r.UnverifiedApps = complete
                ? signers.Where(s => s.Certificates.Count == 0 && r.WatchApps.All(w => w.Package != s.Package))
                    .Select(s => s.Package).ToList()
                : null;
        }
        r.ScreenReaders = await ScreenReadersAsync(r, serial);
    }

    /// <summary>
    /// Repete só a verificação de espionagem e passa o resultado para o relatório. Falso, e o relatório
    /// fica como estava, quando o telemóvel não respondeu.
    /// </summary>
    public async Task<bool> CheckWatchAgainAsync(DeviceReport report, string serial, CancellationToken ct)
    {
        _ct = ct;
        try
        {
            var fresh = new DeviceReport { Platform = "android" };
            await CollectWatchAsync(fresh, serial);
            if (fresh.WatchApps is null) return false;
            // Só se repete a auditoria que já tinha sido feita, mesmo que tenha ficado a meio.
            if (report.SnapshotResults().Keys.Any(k => k.StartsWith("security.audit.", StringComparison.Ordinal))) await CollectAppAuditAsync(fresh, serial);
            SpywareList.HideNames(fresh);
            (report.WatchApps, report.UnverifiedApps, report.ScreenReaders) = (fresh.WatchApps, fresh.UnverifiedApps, fresh.ScreenReaders);
            foreach (var (key, check) in fresh.SnapshotResults()) report.Set(key, check.Status, check.Value, check.Detail);
            return true;
        }
        finally
        {
            _ct = CancellationToken.None;
        }
    }

    private async Task CollectSecurityAsync(DeviceReport r, string serial, Dictionary<string, string> props)
    {
        string? Prop(string name) => props.TryGetValue(name, out var v) ? v : null;

        // Aqui e não na auditoria de apps, que só corre com a loja ligada à conta.
        await CollectWatchAsync(r, serial);

        // IMEI — service call funciona no shell de muitos dispositivos;
        // quando o fabricante bloqueia, sai como "info" sem quebrar o scan.
        var imei = ParseImei(await AdbAsync(serial, AdbCommands.ReadImei()));
        if (imei is not null)
            r.Set("identity.imei", "info", imei);

        // Bootloader / tamper indicators
        var vbState = Prop("ro.boot.verifiedbootstate");
        var buildTags = Prop("ro.build.tags");
        var bootloader = AndroidDecisions.Bootloader(vbState);
        r.Set("security.bootloader", bootloader.Status, bootloader.Value, bootloader.Note);
        // Prop ausente é «não se sabe», nunca «pass»: uma compilação que não
        // expõe as tags não provou ser de produção — e com o passo identity
        // saltado os props chegam vazios, o que tornava este caso sistemático.
        if (buildTags is null)
            r.Set("security.build", "skipped", "prop ausente",
                "ro.build.tags não exposto neste Android — não verificável");
        else if (buildTags.Contains("test-keys"))
            r.Set("security.build", "warn", buildTags, "compilação assinada com chaves de teste; software modificado");
        else
            r.Set("security.build", "pass", buildTags);
        var su = await AdbAsync(serial, AdbCommands.WhichSu());
        if (!string.IsNullOrWhiteSpace(su))
            r.Set("security.root", "warn", "su encontrado", "O equipamento pode ter root");

        // SELinux + encriptação — flags de segurança para avaliação de retoma
        var selinux = (await AdbAsync(serial, AdbCommands.GetEnforce()))?.Trim();
        if (!string.IsNullOrWhiteSpace(selinux))
            r.Set("security.selinux", selinux == "Enforcing" ? "pass" : "warn", selinux,
                selinux == "Enforcing" ? "proteção de kernel ativa" : "SELinux desativado — software modificado");
        var crypto = Prop("ro.crypto.state");
        if (!string.IsNullOrWhiteSpace(crypto))
            r.Set("security.crypto", crypto == "encrypted" ? "pass" : "info", crypto,
                crypto == "encrypted" ? "dados do utilizador encriptados em repouso"
                    : "encriptação dos dados do utilizador não confirmada");

        // ── Flags de bloqueio — o que decide uma retoma de usado ──────────
        // Contas Google/Samsung ativas: não é defeito (todo o telefone de um
        // cliente as tem), mas um factory reset dispara FRP e o aparelho fica
        // preso à conta — bloqueia revenda até serem desvinculadas.
        var accounts = await AdbAsync(serial, AdbCommands.DumpsysAccount());
        // «Não sei» é skipped, nunca warn (capava a nota em C com
        // «conta(s) ativas» inventadas em todo o Samsung) nem pass
        // (tranquilizava às cegas o veredicto que tranca a revenda).
        var acc = AndroidDecisions.SecurityAccounts(AdbParsing.ParseAccountCount(accounts));
        r.Set("security.accounts", acc.Status, acc.Value, acc.Note);

        // MDM: device/profile owner = gerido por empresa ou preso a leasing —
        // red flag máxima para retoma.
        var policy = await AdbAsync(serial, AdbCommands.DumpsysDevicePolicy());
        // "Device Owner Type: -1" é o dump de um Android SEM gestão: a
        // substring "Device Owner" dava falso positivo e, como security.mdm
        // está nos HardLocks do Grader, capava o grau em D.
        var mdm = AndroidDecisions.Mdm(AdbParsing.HasDeviceOwner(policy), AdbParsing.HasProfileOwner(policy),
            Install.CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy ?? ""));
        r.Set("security.mdm", mdm.Status, mdm.Value, mdm.Note);

        // Knox / warranty bit + OEM unlock — o que o fabricante usa para
        // recusar garantia numa retoma.
        var warrantyBit = Prop("ro.boot.warranty_bit") ?? Prop("ro.warranty_bit");
        if (warrantyBit is "0" or "1")
            r.Set("security.warranty", warrantyBit == "1" ? "fail" : "pass",
                warrantyBit == "1" ? "Knox queimado (0x1)" : "intacto",
                warrantyBit == "1"
                    ? "garantia oficial perdida — o fabricante recusa reparação"
                    : null);
        var flashLocked = Prop("ro.boot.flash.locked"); // 1 = bloqueado
        var oemUnlock = Prop("sys.oem_unlock_allowed"); // 1 = permitido
        if (flashLocked == "0" || oemUnlock == "1")
            r.Set("security.oemunlock", "warn",
                flashLocked == "0" ? "bootloader desbloqueado" : "desbloqueio OEM permitido",
                "software modificável — afeta garantia e valor de retoma");
        else if (flashLocked == "1" || oemUnlock == "0")
            r.Set("security.oemunlock", "pass", "bootloader bloqueado");
    }

    private async Task CollectHardwareAsync(DeviceReport r, string serial)
    {
        // Desgaste da memória interna: raro sem root, mas quando exposto é um
        // aviso "vai morrer" que nenhuma app de cliente mostra.
        var wear = AndroidDecisions.StorageWear(await AdbAsync(serial, AdbCommands.ProbeStorageWear()));
        r.Set("storage.wear", wear.Status, wear.Value, wear.Note);

        // O próprio Android diz se já está a travar o telemóvel por causa do calor.
        var heat = AndroidDecisions.HeatAlert(await AdbAsync(serial, AdbCommands.DumpsysThermalService(), 5000));
        r.Set("thermal.status", heat.Status, heat.Value, heat.Note);

        // Storage
        var df = await AdbAsync(serial, AdbCommands.DfData());
        var dfLine = df?.Split('\n').LastOrDefault(l => l.Contains('%'));
        if (dfLine is not null)
        {
            var cols = Regex.Split(dfLine.Trim(), @"\s+");
            if (cols.Length >= 6)
            {
                var pctUsed = cols[^2];
                // "info": disco cheio é uso normal do cliente, não defeito
                r.Set("storage", "info",
                    $"{pctUsed} usado", $"livre: {cols[^3]} KB — utilização normal, não é defeito de hardware");
            }
        }

        // RAM
        var mem = await AdbAsync(serial, AdbCommands.ReadMemInfo());
        var memKb = Match(mem, @"MemTotal:\s+(\d+)");
        if (long.TryParse(memKb, out var kb))
            r.Set("memory", "info", $"{kb / 1048576.0:0.#} GB RAM");

        // Screen
        var wmSize = Match(await AdbAsync(serial, AdbCommands.WmSize()), @"(\d+x\d+)");
        if (wmSize is not null)
            r.Set("display", "info", wmSize, "Resolução física — teste visual no menu de testes");

        // Sensors inventory
        var sensors = await AdbAsync(serial, AdbCommands.DumpsysSensorService());
        var sensorCount = AdbParsing.CountSensors(sensors);
        // Todos os telemóveis têm sensores: zero é uma lista que não se leu.
        if (sensorCount > 0)
            r.Set("sensors", "info", $"{sensorCount} detetados",
                AdbParsing.SensorList(sensors) is { Length: > 0 } list ? list : null);
        else
            r.Set("sensors", "skipped", "não lido", "a lista de sensores não foi lida neste aparelho");

        // Uptime / last reboot
        var uptime = (await AdbAsync(serial, AdbCommands.Uptime()))?.Trim();
        if (!string.IsNullOrWhiteSpace(uptime))
            r.Raw["uptime"] = uptime;
    }

    /// <summary>
    /// Bateria: dumpsys dá nível/temperatura/saúde/estado de carga, sysfs dá
    /// ciclos e capacidade e o batterystats a estimativa aprendida. Sem
    /// bateria (`present: false`, bancada/emulador) nada disto é medível —
    /// fica `skipped` em vez de inventar 0 °C, 0,00 V ou "estado 1".
    /// </summary>
    private async Task CollectBatteryAsync(DeviceReport r, string serial)
    {
        var batt = await AdbAsync(serial, AdbCommands.DumpsysBattery());
        if (AndroidDecisions.BatteryPresence(AdbParsing.ParsePresent(batt)) is { } absent)
        {
            r.Set("battery.present", absent.Status, absent.Value, absent.Note);
            return;
        }

        var level = AdbParsing.BatteryField(batt, "level");
        if (level is not null)
            r.Set("battery.level", "info", $"{level}%");

        // 0 é ausência de leitura, não 0 °C.
        var temp = AdbParsing.BatteryField(batt, "temperature");
        var tempOk = AdbParsing.TryDouble(temp, out var t) && t > 0;
        if (tempOk)
            r.Set("battery.temperature",
                t / 10 > 40 ? "warn" : "info", $"{t / 10:0.#}°C");

        // `health: 1` é BATTERY_HEALTH_UNKNOWN — ausência de dado, não defeito.
        var health = AdbParsing.BatteryField(batt, "health");
        var healthText = health switch
        {
            "2" => "good", "3" => "overheat", "4" => "dead",
            "5" => "over-voltage", "6" => "failure", _ => null,
        };
        if (health is "1")
            r.Set("battery.health", "unavailable", "desconhecido (UNKNOWN)",
                "o kernel não reporta saúde da bateria — não é defeito");
        else if (healthText is not null)
            r.Set("battery.health", healthText == "good" ? "pass" : "warn", healthText);

        // Estado de carga + fonte — "a carregar por USB a X%" distingue
        // porta lenta de carregador de parede quando o cliente diz "não carrega".
        var battStatus = AdbParsing.BatteryField(batt, "status");
        var battStatusText = battStatus switch
        {
            "2" => "a carregar", "3" => "a descarregar",
            "4" => "sem carga", "5" => "cheia", _ => null,
        };
        var pluggedText = AdbParsing.PowerSource(batt) switch
        {
            "AC" => "carregador de parede", "USB" => "USB",
            "Wireless" => "carregamento sem fios", "Dock" => "base de carga", _ => null,
        };
        if (battStatusText is not null)
            r.Set("battery.status", "info", battStatusText,
                pluggedText is null ? null : $"fonte: {pluggedText}");

        var voltage = AdbParsing.BatteryField(batt, "voltage");
        if (AdbParsing.TryDouble(voltage, out var mv) && mv > 0)
        {
            var volts = AndroidDecisions.BatteryVoltage(mv);
            r.Set("battery.voltage", volts.Status, volts.Value, volts.Note);
        }

        var tech = Match(batt, @"technology: (.+)");
        if (!string.IsNullOrWhiteSpace(tech))
            r.Set("battery.technology", "info", tech);

        // Carga restante medida pelo fuel gauge (µAh) — dado bruto, serve de
        // referência para degradacao entre scans (histórico local).
        var chargeCounter = Match(batt, @"Charge counter: (\d+)");

        if (AdbParsing.TryLong(chargeCounter, out var cc) && cc > 0)
            r.Set("battery.charge_now", "info", $"{cc / 1000} mAh",
                "carga atual medida pelo fuel gauge");

        // Samsung OneUI: mSavedBatteryAsoc já veio no primeiro dumpsys —
        // gravação provisória ANTES dos probes em baixo. Se o orçamento
        // expirar no sysfs/batterystats, o relatório parcial não deita fora
        // uma leitura que já estava na mão; a capacidade real, quando
        // existe, sobrescreve esta entrada mais abaixo.
        if (AndroidDecisions.CapacityFromSavedAsoc(AdbParsing.ParseSavedAsoc(batt)) is { } savedEarly)
            r.Set("battery.capacity", savedEarly.Status, savedEarly.Value, savedEarly.Note);

        // Ciclos + capacidade real onde o fabricante expõe (Samsung, Pixel…).
        // Um só shell para todos os nós sysfs — cada `adb shell cat` custava
        // um roundtrip inteiro. Xiaomi/Qualcomm expõem a capacidade no nó
        // `bms` (alguns no max170xx) em vez de `battery`.
        // O probe marca cada nó: «missing» (o aparelho não expõe),
        // «denied» (existe mas o shell não lê — requer root) ou o valor.
        // Sem a distinção, uma leitura bloqueada por permissões saía como
        // "não disponível" e a bancada não sabia que o root a expõe.
        var sysfsDump = await AdbAsync(serial, AdbCommands.ProbeBatterySysfs());
        var sysfs = new Dictionary<string, string>(StringComparer.Ordinal);
        var sysfsState = new Dictionary<string, string>(StringComparer.Ordinal);
        DeepReadingParsing.ParseMarkedSysfs(sysfsDump, sysfs, sysfsState);
        string? Sysfs(string node)
            => sysfs.TryGetValue(node, out var v) && v.Length > 0 ? v : null;
        // «requer root» se ALGUM nó da família existe mas está bloqueado;
        // «não disponível» quando todos faltam. Um nó com valor não declara
        // estado nenhum — a leitura já saiu.
        string? DeepState(params string[] nodes)
        {
            if (nodes.Any(n => sysfs.ContainsKey(n))) return null;
            if (nodes.Any(n => sysfsState.TryGetValue(n, out var st) && st == "denied"))
                return "requer root";
            if (nodes.Any(n => sysfsState.TryGetValue(n, out var st) && st is "denied" or "missing"))
                return "não disponível neste aparelho";
            return "não disponível neste aparelho";
        }
        // Primeiro nó com um número positivo — um valor inválido não vazio
        // num nó não bloqueia o seguinte (a lógica de antes do batch).
        string? FirstNumeric(params string[] nodes)
        {
            foreach (var node in nodes)
                if (AdbParsing.TryDouble(Sysfs(node), out var d) && d > 0)
                    return Sysfs(node);
            return null;
        }
        var cycles = Sysfs("battery/cycle_count");
        var chargeFull = FirstNumeric("battery/charge_full",
            "bms/charge_full", "max170xx_battery/charge_full");
        var chargeDesign = FirstNumeric("battery/charge_full_design",
            "bms/charge_full_design", "max170xx_battery/charge_full_design");
        // A Samsung conta os ciclos em battery_cycle; sem ele, no dumpsys.
        if ((DeepReadingParsing.ParseCycleCount(cycles)
                ?? DeepReadingParsing.ParseCycleCount(Sysfs("battery/battery_cycle"))
                ?? AdbParsing.ParseSavedCycles(batt)) is { } c and > 0)
            r.Set("battery.cycles", c > 800 ? "warn" : "info",
                c.ToString(CultureInfo.InvariantCulture),
                c > 800 ? "acima de ~800 ciclos a degradação é esperada" : null);
        else if (DeepState("battery/cycle_count") is { } cyclesState)
            r.Set("battery.cycles", "unavailable", cyclesState,
                "o contador de ciclos não é exposto por todas as marcas");
        else if (AdbParsing.TryLong(cycles?.Trim(), out var zero) && zero == 0)
            r.Set("battery.cycles", "unavailable", "não disponível neste aparelho",
                "o contador está a zero, há marcas que não o preenchem");

        double? designMah = null;
        if (AdbParsing.TryDouble(chargeDesign?.Trim(), out var cd) && cd > 0)
            designMah = AdbParsing.NormalizeMah(cd);
        if (AdbParsing.TryDouble(chargeFull?.Trim(), out var cf) && cf > 0 && designMah is > 0)
        {
            var cfMah = AdbParsing.NormalizeMah(cf);
            var pct = cfMah / designMah.Value * 100;
            r.Set("battery.capacity", pct >= 80 ? "pass" : pct >= 60 ? "warn" : "fail",
                $"{pct:0}%",
                $"Capacidade real {cfMah:0} / design {designMah.Value:0} mAh — " +
                (pct < 80 ? "bateria degradada" : "saúde boa"));
        }

        // A leitura Samsung (mSavedBatteryAsoc) já foi gravada
        // provisoriamente antes do probe sysfs — se a capacidade real não
        // apareceu, é ela que fica.

        // Capacidade aprendida pelo Android nas cargas completas: serve quando
        // o fabricante não expõe charge_full.
        var stats = await AdbAsync(serial, AdbCommands.DumpsysBatteryStatsCapacity(), 10000);
        if (AdbParsing.ParseLearnedCapacity(stats) is { } learnedMah)
            r.Set("battery.capacity_learned", "info", $"{learnedMah:0} mAh",
                "estimativa aprendida pelo Android — compara com a capacidade de design");

        // Nem sysfs, nem asoc, nem estimativa: a leitura declara-se
        // explicitamente — «requer root» quando o nó existe mas está
        // bloqueado, «não disponível» quando o aparelho não o expõe.
        // O cálculo precisa do par real+design: uma capacidade real legível
        // com o design em falta/bloqueado também fica sem percentagem — o
        // estado olha para as duas famílias de nós.
        // A percentagem exige o PAR real+design: o estado vem da família
        // que falta — um valor legível numa não esconde a falta da outra.
        string[] realNodes = ["battery/charge_full", "bms/charge_full", "max170xx_battery/charge_full"];
        string[] designNodes = ["battery/charge_full_design", "bms/charge_full_design", "max170xx_battery/charge_full_design"];
        bool AnyDenied(string[] nodes) =>
            nodes.Any(n => sysfsState.TryGetValue(n, out var st) && st == "denied");
        var realOk = realNodes.Any(n => sysfs.ContainsKey(n));
        var designOk = designNodes.Any(n => sysfs.ContainsKey(n));
        // Valores brutos — o desconto dos nós alternativos quando a família
        // já produziu valor é regra da função pura, testada diretamente.
        var fb = DeepReadingParsing.CapacityFallbackState(
            realOk, designOk, AnyDenied(realNodes), AnyDenied(designNodes));
        if (!r.Results.ContainsKey("battery.capacity")
            && !r.Results.ContainsKey("battery.capacity_learned")
            && fb is { } capState)
            r.Set("battery.capacity", "unavailable", capState.state,
                capState.partial
                    ? "parte dos nós exige root mas o resto não existe no aparelho — root não chega"
                    : realOk && !designOk
                        ? "capacidade real legível mas sem o valor de fábrica — percentagem impossível"
                        : "capacidade real de fábrica não medida neste aparelho");
    }

    /// <summary>
    /// Auditoria de apps do pacote Pro — só leitura, nenhuma ação no
    /// aparelho. Checks que dependem da lista de apps ficam `skipped`
    /// quando o `pm` não responde; nunca se escreve "tudo bem" às cegas.
    /// </summary>
    private async Task CollectAppAuditAsync(DeviceReport r, string serial)
    {
        var apps = AndroidSecurityAudit.ParseUserPackages(
            await AdbAsync(serial, AdbCommands.ListPackages(userOnly: true, includeInstaller: true, userZero: false), 15000));

        if (apps is null)
        {
            foreach (var key in AppAuditKeys)
                r.Set(key, "skipped", "apps ilegíveis",
                    "pm list packages não respondeu — auditoria de apps incompleta");
        }
        else
        {
            var sideload = AndroidSecurityAudit.Sideloaded(apps);
            r.Set("security.audit.sideload", sideload.Status, sideload.Value, sideload.Note);

            // Um só `dumpsys package`: por app seriam ~100 arranques de JVM
            // no telemóvel; o dump completo transfere uma vez e filtra-se no Core.
            var grants = AndroidSecurityAudit.ParsePackageDumpGrants(
                await AdbAsync(serial, AdbCommands.DumpsysPackage(), 60000));
            if (grants is null)
            {
                r.Set("security.audit.permissions", "skipped", "dump ilegível",
                    "dumpsys package não respondeu — permissões não auditadas");
            }
            else
            {
                var perms = AndroidSecurityAudit.SensitivePermissions(apps, grants);
                r.Set("security.audit.permissions", perms.Status, perms.Value, perms.Note);
            }

            // Instalação de APKs: REQUEST_INSTALL_PACKAGES é signature|appop —
            // o "install permissions" do dump mostra sempre granted=false para
            // apps de utilizador; a autorização real vive nos AppOps.
            var appOps = AndroidSecurityAudit.ParseInstallPackagesAppOps(
                await AdbAsync(serial, AdbCommands.DumpsysAppOps(), 30000));
            if (appOps is null)
            {
                r.Set("security.audit.installpackages", "skipped", "appops ilegível",
                    "dumpsys appops não respondeu — instalação de APKs não auditada");
            }
            else
            {
                // Política do dispositivo (no_install_unknown_sources) pode
                // bloquear as instalações apesar das autorizações guardadas.
                // Só se consulta o dumpsys user quando há apps autorizadas —
                // no caso comum (nenhuma) poupa-se um adb extra.
                bool? blocked = appOps.Count > 0
                    ? AndroidSecurityAudit.ParseUnknownSourcesBlocked(
                        await AdbAsync(serial, AdbCommands.DumpsysUser(), 15000))
                    : false;
                var inst = AndroidSecurityAudit.InstallPackages(apps, appOps, blocked);
                r.Set("security.audit.installpackages", inst.Status, inst.Value, inst.Note);
            }

            var services = AndroidSecurityAudit.ParseAccessibilityServices(
                await AdbAsync(serial, AdbCommands.SettingsGet("secure", "enabled_accessibility_services")));
            var access = AndroidSecurityAudit.Accessibility(services,
                apps.Select(a => a.Package).ToHashSet(StringComparer.Ordinal));
            r.Set("security.audit.accessibility", access.Status, access.Value, access.Note);
        }

        // Apps de utilizador desativadas (-3): as de sistema desativadas são
        // ruído de OEM (NFC, etc.) e não são ação do técnico.
        var disabled = AndroidSecurityAudit.ParseDisabledPackages(
            await AdbAsync(serial, AdbCommands.ListPackages(userOnly: true, disabledOnly: true, userZero: false), 15000));
        if (disabled is null)
            r.Set("security.audit.disabled", "skipped", "pm ilegível",
                "pm list packages -3 -d não respondeu");
        else
        {
            var dis = AndroidSecurityAudit.DisabledApps(disabled);
            r.Set("security.audit.disabled", dis.Status, dis.Value, dis.Note);
        }

        var verifierOut = await AdbAsync(serial, AdbCommands.ReadVerifierSettings());
        var (enabled, verifyAdb) = AndroidSecurityAudit.ParseVerifierSettings(verifierOut);
        var ver = AndroidSecurityAudit.Verifier(enabled, verifyAdb);
        r.Set("security.audit.verifier", ver.Status, ver.Value, ver.Note);
    }

    /// <summary>Checks da auditoria de apps que dependem da lista `pm list packages -3`.</summary>
    private static readonly string[] AppAuditKeys =
    [
        "security.audit.sideload", "security.audit.permissions",
        "security.audit.installpackages", "security.audit.accessibility",
    ];

    /// <summary>
    /// Aparelhos que já mostraram dar a corrente em microamperes. A unidade é
    /// do aparelho e não muda: sem isto, 15000 µA (15 mA, quase cheio) lia-se
    /// como 15000 mA no meio de uma sessão em microamperes.
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> MicroampDevices = new(StringComparer.Ordinal);

    /// <summary>Leitura instantânea para o ticker — um só adb por tick.</summary>
    public async Task<LiveTelemetry?> ProbeAsync(string serial)
    {
        // `status` vem junto com as leituras e decide a direção: Samsung/Exynos,
        // MediaTek e Huawei reportam corrente negativa a carregar.
        var o = await AdbAsync(serial, AdbCommands.ProbeBatteryLive(), 5000);
        if (o is null) return null;

        if (AdbParsing.IsMicroamps(o.Split('\n')[0])) MicroampDevices[serial] = true;
        var (mA, charging, volts, tempC, pct) =
            AdbParsing.ParseBatteryProbe(o, MicroampDevices.ContainsKey(serial));
        if (mA is null && volts is null && pct is null) return null;
        return new LiveTelemetry(mA, volts, tempC, pct, charging);
    }

    /// <summary>
    /// Zonas térmicas via sysfs (uma shell call, mais leve que dumpsys) —
    /// a bancada cruza a subida da célula com a do SoC para distinguir
    /// "bateria a trabalhar" de "throttling do processador".
    /// </summary>
    public async Task<double?> ProbeSocTempAsync(string serial)
    {
        var o = await AdbAsync(serial, AdbCommands.ProbeThermalZones(), 5000);
        return AdbParsing.ParseSocTemp(o);
    }

    /// <summary>
    /// Frequência média de CPU (MHz) — só a bancada de perfil a usa: um
    /// `scaling_cur_freq` por núcleo online, uma shell call. Sem root nem
    /// nó exposto → null (o check sai skipped, nunca zero).
    /// </summary>
    public async Task<double?> ProbeCpuFreqAsync(string serial)
    {
        var o = await AdbAsync(serial, AdbCommands.ProbeCpuFrequencies(), 5000, allowPartial: true);
        return AdbParsing.ParseCpuFreqMhz(o);
    }

    /// <summary>
    /// Estado de ecrã lido antes de uma sessão (perfil/bancada) mexer nele —
    /// reposto no fim para o aparelho não ficar com brilho/stay-awake
    /// alterados. Campos null = definição não lida (não se inventa valor).
    /// </summary>
    public sealed record ScreenState(string? Brightness, string? BrightnessMode, string? StayOn);

    /// <summary>
    /// Lê brilho, modo de brilho e stay-on-while-plugged-in numa shell call.
    /// `settings get` imprime "null" quando a chave não existe — não é um
    /// valor e não pode virar um `settings put` inventado.
    /// </summary>
    public async Task<ScreenState?> ProbeScreenStateAsync(string serial)
    {
        var o = await AdbAsync(serial, AdbCommands.ProbeScreenState(), 5000);
        return ParseScreenState(o);
    }

    /// <summary>Parse das 3 linhas do probe — "null"/lixo não-numérico → null.</summary>
    internal static ScreenState? ParseScreenState(string? output)
    {
        if (output is null) return null;
        var lines = output.Split('\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static string? Val(string[] ls, int i) =>
            i < ls.Length && ls[i].Length > 0 && ls[i] != "null" && ls[i].All(char.IsDigit)
                ? ls[i] : null;
        var state = new ScreenState(Val(lines, 0), Val(lines, 1), Val(lines, 2));
        _ = AdbCommands.RestoreScreenState(state.Brightness, state.BrightnessMode, state.StayOn);
        return state;
    }

    /// <summary>Repõe o estado de ecrã capturado — uma shell call, ecrã a dormir.</summary>
    public async Task RestoreScreenStateAsync(string serial, ScreenState prior)
    {
        await _exec.ExecuteAsync(serial,
            AdbCommands.RestoreScreenState(prior.Brightness, prior.BrightnessMode, prior.StayOn),
            8000, _ct);
        _ct.ThrowIfCancellationRequested();
    }

    /// <summary>Carga visual da bancada/perfil — comando composto tipado, não shell livre.</summary>
    public Task ApplyScreenStressAsync(string serial) =>
        ExecuteWriteAsync(serial, AdbCommands.ApplyScreenStressState());

    /// <summary>Saída histórica da bancada — brilho automático, stay-awake desligado e ecrã a dormir.</summary>
    public Task ResetBenchScreenStateAsync(string serial) =>
        ExecuteWriteAsync(serial, AdbCommands.ResetBenchScreenState());

    /// <summary>Saída segura do perfil quando não foi possível ler o estado inicial.</summary>
    public Task ResetScreenStateFallbackAsync(string serial) =>
        ExecuteWriteAsync(serial, AdbCommands.ResetScreenStateFallback());

    private async Task ExecuteWriteAsync(string serial, DeviceCommand command)
    {
        await _exec.ExecuteAsync(serial, command, 8000, _ct);
        _ct.ThrowIfCancellationRequested();
    }

    private async Task CollectLogsAsync(DeviceReport r, string serial)
    {
        var crashBuf = await AdbAsync(serial, AdbCommands.LogcatCrash(), 10000);
        var appCrashes = crashBuf?.Split('\n')
            .Count(l => l.Contains("FATAL EXCEPTION")) ?? 0;

        if (crashBuf is not null && crashBuf.Length > 0 && !SpywareList.Mentions(crashBuf, r.WatchApps))
            r.LogsText = crashBuf.Length > 14_000 ? crashBuf[^14_000..] : crashBuf;

        // Gravação incremental: o logcat já foi lido — se o orçamento expirar
        // no dropbox a seguir, o relatório parcial fica com os crashes de
        // apps em vez de deitar fora o que já estava na mão. A contagem
        // completa sobrescreve esta entrada quando o dropbox responde.
        if (crashBuf is not null)
            r.Set("logs.crashes", "info",
                DeviceValueText.CrashCountsPartialText(appCrashes),
                "crashes de apps = software, informativo — não é defeito de hardware");
        else
            r.Set("logs.crashes", "skipped", "não lido", "o registo de falhas não foi lido neste aparelho");

        var drop = await AdbAsync(serial, AdbCommands.ReadDropboxCrashCounts(), 10000);
        // Sem esta leitura fica o que já se escreveu acima: zeros aqui
        // diriam que não houve falhas de sistema.
        if (drop is null) return;
        var dropLines = drop.Split('\n');
        int Count(string kind) => dropLines
            .Where(l => l.Contains(kind, StringComparison.Ordinal))
            .Sum(l => int.TryParse(l.Trim().Split(' ')[0], out var n) ? n : 0);
        // A lista guarda um número fixo de falhas: um componente a cair sem parar empurra
        // os bloqueios para fora. Vale a contagem maior das duas.
        var anrs = Math.Max(Count("anr"),
            int.TryParse((await AdbAsync(serial, AdbCommands.CountAnrFiles(), 8000))?.Trim(), out var files) ? files : 0);
        // SYSTEM_TOMBSTONE é qualquer processo nativo que caiu, apps incluídas, e
        // muitas vezes a única marca de um componente avariado: num A10 real, o
        // NFC caiu centenas de vezes e só ficou aqui. As que já vêm com o nome da
        // app ou do sistema não se contam de novo. Os bloqueios estão nos ANRs.
        var nativeSystem = Count("system_app_native_crash") + Count("system_server_native_crash");
        var tombstones = Count("SYSTEM_TOMBSTONE") - Count("data_app_native_crash");
        var sysCrashes = Count("system_app_crash") + Count("system_server_crash")
            + Count("system_server_watchdog") + Math.Max(nativeSystem, tombstones);
        // O logcat só guarda as últimas linhas: vale a contagem maior das duas.
        appCrashes = Math.Max(appCrashes, Count("data_app_crash") + Count("data_app_native_crash"));

        r.Set("logs.crashes",
            sysCrashes > 3 ? "warn" : "info",
            DeviceValueText.CrashCountsText(appCrashes, anrs, sysCrashes),
            sysCrashes > 3
                ? RepeatedSystemCrashes
                : "crashes de apps = software, informativo — não é defeito de hardware");

        // Um telemóvel que para de repente só deixa marca no registo do arranque
        // anterior. Zero não prova nada (pode não haver registo), por isso não se diz bom.
        var panics = await AdbAsync(serial, AdbCommands.CountKernelPanics(), 20000);
        if (!int.TryParse(panics?.Trim(), out var stops))
            r.Set("logs.panics", "skipped", "não lido", "o registo do arranque anterior não foi lido neste aparelho");
        else if (stops > 0)
            r.Set("logs.panics", "warn", stops.ToString(),
                "o sistema parou de repente; indício de hardware, não prova");

        // Só o conteúdo das falhas diz que parte do telemóvel está a cair. Demora
        // alguns segundos: pergunta-se apenas quando há falhas repetidas.
        if (sysCrashes > 3 && tombstones > 3
            && CrashSource.FromProcesses(await AdbAsync(serial, AdbCommands.ReadTombstoneProcesses(), 25000)) is { } source)
        {
            source = source with
            {
                MinutesSinceLast = CrashSource.MinutesBetween(
                    await AdbAsync(serial, AdbCommands.ReadLastTombstoneTime(), 10000)),
                Off = source.Id == "nfc"
                    && CrashSource.NfcOn(await AdbAsync(serial, AdbCommands.DumpsysNfc(), 10000)) == false,
            };
            r.Set("logs.crashes", "warn", DeviceValueText.CrashCountsText(appCrashes, anrs, sysCrashes),
                $"{RepeatedSystemCrashes}, {source.Detail}");
        }
    }

    private const string RepeatedSystemCrashes = "falhas repetidas de componentes de sistema";

    private enum BugreportAttemptOutcome
    {
        Produced,
        NotProduced,
        Retry,
    }

    /// <summary>Salto explícito escolhido no cartão de erro — distinto de um timeout/erro de leitura.</summary>
    private sealed class ScanStepSkippedByOperatorException : Exception { }

    private sealed record BugreportFailureResolution(
        AndroidScanFailureDecision Decision, bool OperatorAnswered);

    /// <summary>
    /// Contagens de crashes do `adb bugreport` — só corre com consentimento
    /// explícito do operador (o zip contém dados pessoais do dono). Daqui
    /// saem apenas contagens e tipos; o zip é sempre apagado no fim.
    /// </summary>
    private async Task<bool> CollectBugreportCountsAsync(DeviceReport r, string serial,
        IProgress<AndroidScanProgress>? progress, int stepNumber, int totalSteps)
    {
        var outcome = BugreportAttemptOutcome.NotProduced;
        for (var attempt = 1; attempt <= BugreportMaxAttempts; attempt++)
        {
            try
            {
                outcome = await CollectBugreportCountsCoreAsync(r, serial,
                    progress, stepNumber, totalSteps, attempt);
            }
            finally
            {
                // A limpeza é independente do cancelamento de propósito — um
                // dumpstate a correr no aparelho não pode ficar preso por o
                // operador ter desistido. Corre também entre tentativas: o
                // timeout mata o cliente adb, mas o serviço Android podia
                // continuar a ocupar o slot da tentativa seguinte.
                // O marcador só se apaga quando o slot ficou confirmado livre:
                // se a limpeza não conseguiu parar o dumpstate (ou nem o sondou),
                // a prova de posse tem de sobreviver — sem ela o scan seguinte
                // classificava o nosso próprio dumpstate como alheio e nunca
                // mais o libertava.
                if (await CleanupBugreportSlotAsync(serial))
                    try { File.Delete(BugreportMarkerPath(serial, Environment.ProcessId)); } catch { }
            }

            // Sem esta verificação, um cancelamento que chegasse durante a
            // limpeza final era engolido: o relatório voltava «completo» e o
            // diagnóstico cancelado era gravado no histórico. O filtro do
            // orçamento em CollectCoreAsync distingue operador de tempo limite.
            _ct.ThrowIfCancellationRequested();
            if (outcome != BugreportAttemptOutcome.Retry) break;
        }
        return outcome == BugreportAttemptOutcome.Produced;
    }


    /// <summary>null quando a pasta não se conseguiu ler: sem o «antes», não se apaga nada.</summary>
    private async Task<HashSet<string>?> PhoneBugreportsAsync(string serial)
    {
        try
        {
            var list = await _exec.ExecuteAsync(serial, AdbCommands.ListPhoneBugreports(), 8000, CancellationToken.None);
            if (list.ExitCode != 0) return null;
            return (list.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// O Android guarda no telemóvel uma cópia de cada relatório, com dados
    /// pessoais e dezenas de MB. A que esta leitura criou sai com ela.
    /// </summary>
    private async Task RemoveNewPhoneBugreportsAsync(string serial, HashSet<string> before)
    {
        if (await PhoneBugreportsAsync(serial) is not { } after)
        {
            OficinaDiag.Log.AppLog.Write("leitura: não se confirmou se ficou um relatório de falhas no telemóvel");
            return;
        }
        foreach (var name in after.Except(before).Where(n => n != "dumpstate-stats.txt"))
        {
            var removed = false;
            try
            {
                removed = (await _exec.ExecuteAsync(serial, AdbCommands.RemovePhoneBugreport(name), 8000,
                    CancellationToken.None)).ExitCode == 0;
            }
            catch (Exception) { /* nome inesperado ou cabo desligado: os outros ainda se tentam */ }
            if (!removed) OficinaDiag.Log.AppLog.Write("leitura: ficou um relatório de falhas por apagar no telemóvel");
        }
    }

    private static long BugreportEstimateFor(long received)
    {
        // Ordem de grandeza dos zips observados no A10 e em Androids
        // comparáveis. É uma estimativa móvel — nunca uma promessa — e sobe
        // quando a receção real passa a previsão inicial.
        const long baseline = 24L * 1024 * 1024;
        return received < baseline * 0.8 ? baseline : Math.Max(baseline, (long)(received * 1.25));
    }

    private static long? FileLengthOrNull(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : null; }
        catch { return null; }
    }

    private static void ReportBugreportProgress(IProgress<AndroidScanProgress>? progress,
        int stepNumber, int totalSteps, string subphase, string? zipPath = null)
    {
        var received = zipPath is null ? null : FileLengthOrNull(zipPath);
        progress?.Report(new AndroidScanProgress("bugreport", stepNumber, totalSteps,
            AndroidScanStepEvent.Updated, subphase, received,
            received is { } bytes ? BugreportEstimateFor(bytes) : BugreportEstimateFor(0)));
    }

    /// <summary>
    /// Pede a decisão do operador sem pausar o relógio do orçamento: o teto
    /// do scan é em tempo real e inclui a espera da resposta. Assim uma caixa
    /// esquecida no ecrã nunca estende a recolha para lá do máximo anunciado;
    /// se o orçamento vencer, o token do handler resolve como «Saltar».
    /// </summary>
    private async Task<BugreportFailureResolution> ResolveBugreportFailureAsync(
        string error, IProgress<AndroidScanProgress>? progress, int stepNumber, int totalSteps)
    {
        progress?.Report(new AndroidScanProgress("bugreport", stepNumber, totalSteps,
            AndroidScanStepEvent.Failed, Error: error));
        if (_failureHandler is null)
            return new BugreportFailureResolution(AndroidScanFailureDecision.Skip, false);
        var decision = await _failureHandler.ResolveAsync(
            new AndroidScanStepFailure("bugreport", error), _ct);
        return new BugreportFailureResolution(decision, true);
    }

    /// <summary>
    /// Trata uma falha recuperável da contagem profunda: pergunta quando há
    /// operador, regista o motivo simples e transforma «Saltar» num salto de
    /// passo explícito — nunca num passo que a UI fecha como feito.
    /// </summary>
    private async Task<BugreportAttemptOutcome> BugreportFailureAsync(
        DeviceReport r, string error, string reportValue, string reportDetail,
        IProgress<AndroidScanProgress>? progress, int stepNumber, int totalSteps, int attempt)
    {
        if (attempt < BugreportMaxAttempts)
        {
            BugreportFailureResolution resolution;
            try
            {
                resolution = await ResolveBugreportFailureAsync(error,
                    progress, stepNumber, totalSteps);
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                // Um handler que honre o token com exceção não pode apagar a
                // entrada do passo: primeiro regista-se o motivo, depois o
                // cancelamento do scan segue o seu caminho.
                resolution = new BugreportFailureResolution(AndroidScanFailureDecision.Skip, false);
            }
            if (resolution.Decision == AndroidScanFailureDecision.Retry
                && !_ct.IsCancellationRequested)
                return BugreportAttemptOutcome.Retry;
            // Mesmo quando o orçamento vence na mesma corrida, a entrada fica
            // escrita antes de o cancelamento sair — senão o relatório perdia
            // o motivo das contagens profundas faltarem.
            r.Set("logs.bugreport", "skipped", reportValue, reportDetail);
            _ct.ThrowIfCancellationRequested();
            if (resolution.OperatorAnswered)
                throw new ScanStepSkippedByOperatorException();
            return BugreportAttemptOutcome.NotProduced;
        }
        // Na última tentativa já não há decisão a pedir — mas o passo tem de
        // fechar vermelho, nunca como «feito» só porque o scan chegou ao fim.
        progress?.Report(new AndroidScanProgress("bugreport", stepNumber, totalSteps,
            AndroidScanStepEvent.Failed, Error: error));
        r.Set("logs.bugreport", "skipped", reportValue, reportDetail);
        return BugreportAttemptOutcome.NotProduced;
    }

    /// <summary>
    /// «Saltar este passo» cancela o token do passo, não o scan. Sem esta
    /// tradução explícita o bugreport caía no caminho de timeout/erro (ou nem
    /// chegava a ter entrada) e o relatório contradizia a escolha do operador.
    /// </summary>
    private void ThrowIfBugreportStepSkipped(DeviceReport r)
    {
        if (!_stepToken.IsCancellationRequested || _ct.IsCancellationRequested) return;
        r.Set("logs.bugreport", "skipped", "passo saltado",
            "o operador saltou a recolha do bugreport — contagens profundas indisponíveis");
        throw new ScanStepSkippedByOperatorException();
    }

    private async Task<BugreportAttemptOutcome> CollectBugreportCountsCoreAsync(DeviceReport r, string serial,
        IProgress<AndroidScanProgress>? progress, int stepNumber, int totalSteps, int attempt)
    {
        // Pasta dedicada: se a app morrer a meio da recolha, o zip com dados
        // pessoais não fica esquecido no temp comum — a recolha seguinte
        // purga qualquer resíduo antes de produzir o seu.
        var dir = Path.Combine(Path.GetTempPath(), "oficinadiag-bugreport");
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var stale in Directory.GetFiles(dir, "*.zip"))
                try { File.Delete(stale); } catch { }
        }
        catch { }
        var tmp = Path.Combine(dir, $"br-{Guid.NewGuid():N}.zip");
        try
        {
            ReportBugreportProgress(progress, stepNumber, totalSteps, "requesting", tmp);
            // Um dumpstate anterior fica vivo no aparelho quando o cliente adb
            // é morto — o processo host desaparece mas o serviço Android
            // continua e o bugreport seguinte sai imediatamente com
            // «Previous sys dump ... is running». O slot é único: libertamo-lo
            // antes de ocupar, e o finally volta a limpar no cancelamento.
            var (slotFree, slotBusyNote) = await FreeBugreportSlotAsync(serial);
            if (!slotFree)
                return await BugreportFailureAsync(r, "slot-busy", "slot de bugreport ocupado",
                    $"{slotBusyNote} — contagens profundas indisponíveis",
                    progress, stepNumber, totalSteps, attempt);

            // Marcador de posse ANTES de ocupar o slot: é o que distingue um
            // órfão nosso de uma recolha alheia num scan futuro — ver
            // BugreportMarkerPath. Apagado no finally do chamador. Se nem o
            // marcador se consegue escrever, o zip (na mesma pasta) também
            // não nasceria — ocupar o slot era desperdício certo.
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(BugreportMarkerPath(serial, Environment.ProcessId), "");
            }
            catch (Exception ex)
            {
                // O tipo da exceção fica no detalhe técnico: «disco cheio»
                // (IOException) e «sem permissões» (UnauthorizedAccess) pedem
                // ações diferentes do operador, e o suporte precisa de os
                // distinguir sem adivinhar.
                return await BugreportFailureAsync(r, "temp-unavailable", "pasta temporária inacessível",
                    $"não foi possível escrever na pasta temporária ({ex.GetType().Name}) — contagens profundas indisponíveis",
                    progress, stepNumber, totalSteps, attempt);
            }

            // O bugreport domina o orçamento quando o operador o consente:
            // 300 s de comando dentro do teto total do scan, que já inclui
            // uma única retry explícita. O DeviceExec mata a árvore do adb
            // em timeout/cancelamento.
            // O serviço só faz um relatório de cada vez: o que aparecer entre esta
            // lista e o fim do nosso pedido é nosso. O que já lá estava fica.
            var before = await PhoneBugreportsAsync(serial);
            ReportBugreportProgress(progress, stepNumber, totalSteps, "receiving", tmp);
            var activeToken = _stepToken == CancellationToken.None ? _ct : _stepToken;
            // O polling pertence ao passo, não só ao scan: «Saltar este passo»
            // pára já os updates de receção em vez de continuar a mostrar
            // movimento enquanto o adb demora a morrer.
            using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(_ct, activeToken);
            var polling = Task.Run(async () =>
            {
                while (!pollCts.IsCancellationRequested)
                {
                    ReportBugreportProgress(progress, stepNumber, totalSteps, "receiving", tmp);
                    try { await Task.Delay(700, pollCts.Token); }
                    catch (OperationCanceledException) { break; }
                }
            });
            DeviceExecResult result;
            try
            {
                result = await _exec.ExecuteAsync(serial, AdbCommands.Bugreport(tmp),
                    BugreportTimeoutMs, activeToken);
            }
            finally
            {
                pollCts.Cancel();
                try { await polling; } catch { }
                // Antes de qualquer pergunta ao operador: enquanto ela espera,
                // outra pessoa pode criar um relatório que não é nosso.
                if (before is not null && await CleanupBugreportSlotAsync(serial))
                    await RemoveNewPhoneBugreportsAsync(serial, before);
            }
            // Antes de classificar timeout/erro, o cancelamento do token do
            // passo ganha: foi uma escolha explícita do operador, não uma
            // falha do aparelho.
            ThrowIfBugreportStepSkipped(r);
            // O DeviceExec já dá prioridade ao cancelamento na sua própria
            // classificação: se devolveu TimedOut, o prazo do processo venceu
            // mesmo a corrida — e esse facto regista-se ANTES de lançar o
            // cancelamento. Ao contrário, um scan cortado pelo orçamento neste
            // instante exato ficava sem entrada nenhuma em logs.bugreport: nem
            // «tempo limite» nem «cancelado» — a pior das honestidades.
            if (result.TimedOut)
            {
                var outcome = await BugreportFailureAsync(r, "timeout", "tempo limite",
                    $"o bugreport não terminou em {BugreportTimeoutMs / 1000} s — contagens profundas indisponíveis",
                    progress, stepNumber, totalSteps, attempt);
                // O cancelamento/orçamento continua a vencer o scan como um
                // todo — mas a entrada do passo já cá ficou a dizer porquê.
                _ct.ThrowIfCancellationRequested();
                return outcome;
            }
            // Cancelamento sem timeout: salto do passo é decisão do operador;
            // cancelamento do scan continua a ser cancelamento do scan.
            ThrowIfBugreportStepSkipped(r);
            _ct.ThrowIfCancellationRequested();
            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0)
                return await BugreportFailureAsync(r, "not-produced", "bugreport não produzido",
                    "o aparelho não gerou o bugreport — contagens profundas indisponíveis",
                    progress, stepNumber, totalSteps, attempt);
            ReportBugreportProgress(progress, stepNumber, totalSteps, "analyzing", tmp);
            using var zip = System.IO.Compression.ZipFile.OpenRead(tmp);
            var counts = BugreportCrashes.CountEntries(zip);
            // Um clique em «Saltar» durante a análise também é decisão final —
            // o passo não fecha como lido só porque o zip já existia.
            ThrowIfBugreportStepSkipped(r);
            r.Set("logs.bugreport", BugreportCrashes.Status(counts),
                BugreportCrashes.Summarize(counts),
                "contagens do bugreport (com consentimento) — tipos e quantidades; conteúdo nunca extraído/guardado; " +
                "tombstones/panics repetidos são indício de hardware, não prova");
            return BugreportAttemptOutcome.Produced;
        }
        catch (OperationCanceledException)
        {
            ThrowIfBugreportStepSkipped(r);
            throw;
        }
        catch (ScanStepSkippedByOperatorException) { throw; }
        catch (Exception)
        {
            // Nunca rebenta o scan por causa da contagem profunda — mas o
            // operador decide se vale uma segunda tentativa antes de desistir.
            return await BugreportFailureAsync(r, "read-failed", "leitura falhou",
                "o bugreport foi produzido mas não se conseguiu contar",
                progress, stepNumber, totalSteps, attempt);
        }
        finally
        {
            // O slot é limpo pelo chamador depois deste método — aqui fica
            // só o zip, que é deste escopo.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
