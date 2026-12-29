using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Firmware;
using OficinaDiag.Install;
using OficinaDiag.Recipes;

namespace OficinaDiag.Agent;

public sealed record AgentToolResult(bool Ok, string Text);

/// <param name="GetsLocation">Pode receber por SMS onde a pessoa está, e pedi-lo.</param>
public sealed record AgentContact(string Name, string Relation, string Phone, bool GetsLocation = false);

/// <summary>A casa da pessoa. Fica no programa e no telemóvel: a IA nunca a vê.</summary>
public sealed record AgentHome(string Address, double Latitude, double Longitude)
{
    private const string Number = @"(-?\d{1,3}(?:\.\d+)?)";
    private static readonly Regex Pair = new($@"^\s*[@(]?\s*{Number}\s*,\s*{Number}\s*\)?(,[\d.]+[a-z])?\s*$", RegexOptions.Compiled);
    // O alfinete da casa. O «@» é só o centro do ecrã, e serve quando a página é a de um sítio.
    private static readonly Regex Pin = new($@"!3d{Number}!4d{Number}", RegexOptions.Compiled);
    private static readonly Regex View = new($@"/maps/place/[^@\s]*/@{Number},{Number}", RegexOptions.Compiled);
    private static readonly Regex GoogleMaps = new(@"^\s*https://(www\.)?google\.[a-z.]+/maps/\S+\s*$|^\s*https://maps\.google\.[a-z.]+/\S+\s*$", RegexOptions.Compiled);

    /// <summary>Um endereço do Google Maps que diz onde é a casa.</summary>
    public static bool IsMapLink(string text) => GoogleMaps.IsMatch(text) && Coordinates(text) is not null;

    /// <summary>O sítio da casa, tirado do endereço da página do Google Maps ou de «38.71234, -9.14321». Null se não estiver lá.</summary>
    public static (double Latitude, double Longitude)? Coordinates(string pasted)
    {
        // Dois sítios diferentes na mesma página: não se adivinha qual é a casa.
        if (Pin.Matches(pasted).Select(m => m.Value).Distinct().Count() > 1) return null;
        var match = !GoogleMaps.IsMatch(pasted) ? Pair.Match(pasted)
            : Pin.Match(pasted) is { Success: true } pin ? pin : View.Match(pasted);
        if (!match.Success) return null;
        var latitude = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var longitude = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        // 0,0 é o mar: a colagem falhou.
        return Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180 || latitude == 0 && longitude == 0
            ? null : (latitude, longitude);
    }

    public static bool IsAddress(string text) => text.Trim() is { Length: >= 8 and <= 200 } address
        && address.Any(char.IsLetter) && !address.Any(c => char.IsControl(c) && c is not ('\n' or '\r'));
}

/// <summary>Uma aplicação que o agente propõe tirar. As de fábrica só se desligam; as outras apagam-se com os dados.</summary>
public sealed record AgentApp(string Name, string Package, bool Erases);

/// <summary>Uma mudança feita pelo agente e o comando que a desfaz.</summary>
public sealed record AgentChange(string Key, DeviceCommand Undo);

public delegate Task<DeviceExecResult> AgentExecutor(
    DeviceCommand command, int timeoutMs, DeviceAuditUndo? undo, CancellationToken ct);

/// <summary>
/// As mãos do agente. A IA escolhe a ferramenta; aqui decide-se o que ela pode
/// mesmo fazer. A IA lê registos que qualquer aplicação do telemóvel pode
/// escrever, por isso as escritas saem de listas fechadas e o passo sem volta
/// pede sempre a confirmação da pessoa, diga o modelo o que disser.
/// </summary>
public sealed partial class AgentToolbox(AgentExecutor execute)
{
    private const int MaxOutput = 6000;

    // A IA só diz a aplicação; as peças de dentro são com o programa.
    private static readonly Dictionary<string, (string Admin, string Home)> OwnPackages = new(StringComparer.Ordinal)
    {
        [CorujaCleanup.CorujaPackage] = (
            CorujaCleanup.CorujaPackage + "/org.abueloos.os.AbueloDeviceAdminReceiver",
            CorujaCleanup.CorujaPackage + "/org.abueloos.os.HomeActivity"),
    };

    private static readonly HashSet<string> WritableSettings = new(StringComparer.Ordinal)
    {
        "system/screen_off_timeout", "system/screen_brightness_mode", "system/screen_brightness",
        "global/window_animation_scale", "global/transition_animation_scale", "global/animator_duration_scale",
        "global/airplane_mode_radios", "global/low_power", "global/stay_on_while_plugged_in",
        "secure/volume_hush_gesture", "secure/tts_default_synth", "secure/tts_default_locale",
    };

    private static readonly HashSet<string> GrantablePermissions = new(StringComparer.Ordinal)
    {
        "RECORD_AUDIO", "CALL_PHONE", "READ_CONTACTS", "READ_CALL_LOG", "ACCESS_FINE_LOCATION",
        "SEND_SMS", "POST_NOTIFICATIONS", "CAMERA",
    };

    private static readonly HashSet<string> OwnAppOps = new(StringComparer.Ordinal)
    {
        "WRITE_SETTINGS", "SCHEDULE_EXACT_ALARM",
    };


    private static readonly HashSet<string> Changing = new(StringComparer.Ordinal)
    {
        "mudar_nfc", "mudar_definicao", "mudar_operacao", "parar_aplicacao", "libertar_temporarios",
    };

    private bool _mayChange;
    private readonly List<AgentChange> _changes = [];

    public IReadOnlyList<AgentChange> Changes => _changes;

    /// <summary>Verdade depois do passo sem volta: já não há «desfazer tudo».</summary>
    public bool PastPointOfNoReturn { get; private set; }

    /// <summary>O pedido de administrador chegou a sair: a Coruja pode estar ativa mesmo sem confirmação.</summary>
    public bool OwnerAttempted { get; private set; }

    /// <summary>Confirmação da pessoa antes do que não tem volta. Sem ela, recusa.</summary>
    public Func<CancellationToken, Task<bool>>? ConfirmOwner { get; init; }

    /// <summary>Mostra os contactos com os números à vista e pede o sim. O segundo valor é quem a Urgência chama.</summary>
    public Func<IReadOnlyList<AgentContact>, AgentContact?, CancellationToken, Task<bool>>? ConfirmContacts { get; init; }

    /// <summary>
    /// Pergunta a morada à pessoa e pede o sim. É tudo entre o programa e ela: a IA só fica a saber se ficou posta.
    /// Null se a pessoa não a quiser pôr.
    /// </summary>
    public Func<CancellationToken, Task<AgentHome?>>? AskHome { get; init; }

    /// <summary>Os mapas das ruas à volta de uma casa, já no computador. As coordenadas não saem do programa.</summary>
    public Func<AgentHome, CancellationToken, Task<IReadOnlyList<WalkMap>>>? GetMaps { get; init; }

    /// <summary>Verdade enquanto os mapas passam para o telemóvel; falso quando acaba.</summary>
    public Action<bool>? CopyingMaps { get; init; }

    /// <summary>Mostra a lista de aplicações a tirar e pede o sim, uma só vez.</summary>
    public Func<IReadOnlyList<AgentApp>, CancellationToken, Task<bool>>? ConfirmApps { get; init; }

    /// <summary>Qual das aplicações está a ser tirada, a contar de 1, e quantas são. Null quando acaba.</summary>
    public Action<(int Number, int Total, string Name)?>? Removing { get; init; }

    /// <summary>
    /// Numa conversa ninguém pediu ainda para mexer no telemóvel: a primeira
    /// mudança pede o sim, uma só vez. Null quando o próprio pedido já o deu.
    /// </summary>
    public Func<CancellationToken, Task<bool>>? ConfirmChanges { get; init; }

    /// <summary>Falso com o cabo fora: só há as medições guardadas.</summary>
    public Func<bool> PhoneReady { get; init; } = () => true;

    /// <summary>
    /// Só num iPhone: lê «bateria» ou «falhas» agora, ou devolve null se ele não respondeu.
    /// Não há mais nada para ler em direto nem para mudar.
    /// </summary>
    public Func<string, CancellationToken, Task<string?>>? ReadIphone { get; init; }

    /// <summary>
    /// Conta à equipa uma falha do programa: a última ferramenta que falhou e o texto da IA.
    /// Null sem o sim da pessoa.
    /// </summary>
    public Action<string, string>? ReportProblem { get; init; }

    private const int MaxReports = 3;
    private readonly List<string> _contactNames = [];
    private string _lastFailed = "";
    private int _reports;

    /// <summary>As apps de vigilância que o diagnóstico encontrou: algumas só se conhecem pela assinatura.</summary>
    public Func<IReadOnlyList<WatchApp>?> WatchApps { get; init; } = () => null;

    /// <summary>O que o programa já mediu neste telemóvel.</summary>
    public Func<string>? Diagnosis { get; init; }

    /// <summary>Mostra um pedido à pessoa, com um botão por resposta possível, e devolve o que ela respondeu.</summary>
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<string>>? AskPerson { get; init; }

    /// <summary>Devolve o ficheiro já verificado de um artefacto desta instalação.</summary>
    public Func<string, CancellationToken, Task<string>>? ResolveArtifact { get; init; }

    /// <summary>Procura a última versão oficial do sistema (modelo, país, versão instalada). Null fora de um Samsung.</summary>
    public Func<string, string, string, CancellationToken, Task<SamsungSystemResult>>? LookForSystem { get; init; }

    /// <summary>
    /// Descarrega o sistema oficial (modelo, país, versão) para o computador e verifica-o.
    /// Mostra o tamanho e pede o sim. Só no perfil Técnico, e nunca mexe no telemóvel.
    /// </summary>
    public Func<string, string, string, CancellationToken, Task<SamsungDownloadOutcome>>? DownloadSystem { get; init; }

    /// <summary>
    /// Instala o sistema já descarregado, com o seu próprio sim, ou continua o que ficou a meio se
    /// receber null. Só no perfil Técnico.
    /// </summary>
    public Func<SamsungTarget?, CancellationToken, Task<SamsungInstallOutcome>>? InstallSystem { get; init; }

    /// <summary>O perfil pode mudar entre pedidos da mesma conversa.</summary>
    public Func<bool> CanManageSystem { get; init; } = () => true;

    // A conversa fica aberta para assistência, mas a autorização para ligar a localização termina aqui.
    private bool _installationEnded;
    public void EndInstallation() => _installationEnded = true;

    /// <summary>Verdade com uma instalação a meio: o telemóvel pode não responder a leituras.</summary>
    public Func<bool> InstallPending { get; init; } = () => false;

    /// <summary>Verdade se a instalação a meio foi autorizada a apagar tudo.</summary>
    public Func<bool> PendingErase { get; init; } = () => false;

    private readonly HashSet<string> _publicValues = new(StringComparer.Ordinal);

    /// <summary>Versões do sistema já lidas: parecem números de série e não identificam ninguém.</summary>
    public IReadOnlySet<string> PublicValues => _publicValues;

    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    /// <summary>Só se anuncia o que esta sessão sabe mesmo fazer.</summary>
    public IReadOnlyList<string> Names => ReportProblem is null || InWatchService ? PhoneNames : [.. PhoneNames, "relatar_problema"];

    private IReadOnlyList<string> PhoneNames
    {
        get
        {
            if (InWatchService) return WatchNames();
            if (ReadIphone is not null)
                return AskPerson is null ? ["ver_estado", "esperar", "concluir"] : ["ver_estado", "esperar", "concluir", "pedir_a_pessoa"];
            if (CanManageSystem() && InstallSystem is not null && InstallPending() && !PhoneReady())
                return AskPerson is null ? ["ver_estado", "esperar", "concluir", "instalar_sistema"]
                    : ["ver_estado", "esperar", "concluir", "pedir_a_pessoa", "instalar_sistema"];
            if (!PhoneReady()) return AskPerson is null ? ["ver_estado", "concluir"] : ["ver_estado", "concluir", "pedir_a_pessoa"];
            List<string> names =
            [
                "ver_estado", "ver_aplicacao", "ver_definicao", "esperar", "concluir", "mudar_nfc",
                "mudar_definicao", "mudar_operacao", "parar_aplicacao", "libertar_temporarios", "tecla",
            ];
            if (AskPerson is not null) names.Add("pedir_a_pessoa");
            if (LookForSystem is not null) names.Add("procurar_sistema");
            if (CanManageSystem() && LookForSystem is not null && DownloadSystem is not null) names.Add("descarregar_sistema");
            if (CanManageSystem() && LookForSystem is not null && InstallSystem is not null) names.Add("instalar_sistema");
            if (ConfirmContacts is not null) names.Add("por_contactos");
            if (AskHome is not null) names.Add("por_morada");
            if (ConfirmApps is not null) names.AddRange(["tirar_aplicacoes", "repor_aplicacao"]);
            if (ResolveArtifact is not null)
                names.AddRange(["instalar_aplicacao", "tornar_administrador", "dar_papel", "dar_permissao",
                    "abrir_aplicacao", "abrir_ligacoes", "acertar_hora", "botoes_navegacao",
                    "desligar_bloqueio_ecra", "isentar_bateria", "permitir_nao_incomodar", "ligar_familia", "abrir_voz"]);
            return names;
        }
    }

    public async Task<AgentToolResult> RunAsync(string name, JsonObject args, CancellationToken ct)
    {
        var result = await RunCheckedAsync(name, args, ct);
        if (!result.Ok && name != "relatar_problema") _lastFailed = name;
        return result;
    }

    private async Task<AgentToolResult> RunCheckedAsync(string name, JsonObject args, CancellationToken ct)
    {
        if (!Names.Contains(name)) return Refuse("esta ferramenta não existe aqui");
        // Tirar uma app de vigilância pode avisar quem vigia: os avisos estão naquele ecrã e não aqui.
        // A resposta é a mesma quer ela esteja instalada quer não.
        if (SpywareList.Mentions(args.ToJsonString(), Hidden))
            return Refuse(InWatchService ? "usa a marca que veio em ver_espionagem, por exemplo [app 1]" : "esta aplicação só se trata no ecrã «Verificar espionagem», no Diagnóstico; diz isso à pessoa e não a tires");
        if (ConfirmChanges is not null && !_mayChange && Changing.Contains(name))
        {
            _mayChange = await ConfirmChanges(ct);
            if (!_mayChange) return Refuse("a pessoa não quis mudanças no telemóvel; explica o que farias e porquê");
        }
        try
        {
            KeepBefore();
            return WithoutWatchApps(await DispatchAsync(name, args, ct));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            return Refuse(ex.Message);
        }
    }

    /// <summary>
    /// O ecrã «Verificar espionagem» promete que o resultado não segue para a IA. Qualquer leitura
    /// pode trazer o nome de uma dessas apps, por isso o travão está à saída de todas.
    /// </summary>
    private AgentToolResult WithoutWatchApps(AgentToolResult result)
    {
        if (!SpywareList.Mentions(result.Text, Hidden)) return result;
        var rest = SpywareList.WithoutMentions(result.Text, Hidden);
        return string.IsNullOrWhiteSpace(rest) ? Refuse("esta leitura não se pode mostrar") : result with { Text = rest };
    }

    /// <summary>Repõe o que mudou, da última mudança para a primeira. Devolve quantas falharam.</summary>
    public async Task<int> UndoAsync(CancellationToken ct = default)
    {
        for (var i = _changes.Count - 1; i >= 0; i--)
            if ((await execute(_changes[i].Undo, 15000, null, ct)).ExitOk)
                _changes.RemoveAt(i);
        return _changes.Count;
    }

    private async Task<AgentToolResult> DispatchAsync(string name, JsonObject args, CancellationToken ct)
    {
        switch (name)
        {
            case "ver_estado": return await ReadStateAsync(Text(args, "parte"), ct);
            case "ver_aplicacao": return await ReadPackageAsync(Text(args, "pacote"), ct);
            case "ver_espionagem": return ReadWatch();
            case "pedir_decisao": return await DecideAsync(ct);
            case "limpar_aplicacao": return await CleanAppAsync(args, ct);
            case "fechar_portas": return await CloseDoorsAsync(ct);
            case "verificar_outra_vez": return await CheckAgainAsync(ct);
            case "escrever_relatorio": return await WriteReportAsync(args, ct);
            case "ver_definicao":
                return await RunAsync(AdbCommands.SettingsGet(Text(args, "grupo"), Text(args, "chave")), ct);
            case "relatar_problema": return TellTeam(args);
            case "procurar_sistema": return await LookForSystemAsync(ct);
            case "descarregar_sistema": return await DownloadSystemAsync(ct);
            case "instalar_sistema": return await InstallSystemAsync(args, ct);
            case "esperar":
                var seconds = Math.Clamp(Number(args, "segundos"), 1, 300);
                await Wait(TimeSpan.FromSeconds(seconds), ct);
                return new(true, $"passaram {seconds} segundos");
            case "pedir_a_pessoa":
                return new(true, "A pessoa respondeu: " + KeepPrivate(await AskPerson!(Text(args, "instrucao"), Answers(args), ct)));
            case "mudar_nfc":
                var on = Flag(args, "ligado");
                // Já estar como se pediu não é uma mudança: desfazê-la trocava o estado de origem.
                var nfc = await execute(AdbCommands.DumpsysNfc(), 10000, null, ct);
                // Sem saber como estava não havia como desfazer: não se muda.
                if (CrashSource.NfcOn(nfc.Output) is not { } before) return new(false, "falhou: não consegui ler se o NFC está ligado");
                if (before == on)
                    return new(true, on ? "o NFC já estava ligado" : "o NFC já estava desligado");
                return await ChangeAsync("nfc", AdbCommands.SetNfc(on), AdbCommands.SetNfc(before), ct);
            case "mudar_definicao": return await ChangeSettingAsync(args, ct);
            case "mudar_operacao": return await ChangeAppOpAsync(args, ct);
            case "parar_aplicacao": return await RunAsync(AdbCommands.ForceStop(Text(args, "pacote")), ct);
            case "libertar_temporarios": return await RunAsync(AdbCommands.TrimCaches(), ct, 120000);
            case "tecla":
                return Text(args, "tecla") switch
                {
                    "WAKEUP" => await RunAsync(AdbCommands.KeyEvent("KEYCODE_WAKEUP"), ct),
                    _ => Refuse("só a tecla WAKEUP está disponível; pede à pessoa para carregar nas outras"),
                };

            case "instalar_aplicacao":
                var path = await ResolveArtifact!(Text(args, "artefacto"), ct);
                return await RunAsync(AdbCommands.Install(path), ct, 180000);
            case "tornar_administrador": return await SetOwnerAsync(OwnPackages[OwnPackage(args)].Admin, ct);
            case "dar_papel":
                return await CompositeAsync(CorujaRecipeActions.EnsureRoleAsync, ct,
                    ("role", Text(args, "papel")), ("package", OwnPackage(args)));
            case "dar_permissao":
                var permission = Text(args, "permissao").Replace("android.permission.", "", StringComparison.Ordinal);
                if (!GrantablePermissions.Contains(permission)) return Refuse("permissão fora da lista permitida");
                return await RunAsync(AdbCommands.PmGrant(OwnPackage(args), "android.permission." + permission), ct);
            case "abrir_aplicacao": return await RunAsync(AdbCommands.StartActivity(OwnPackages[OwnPackage(args)].Home), ct);
            case "abrir_ligacoes":
                return await RunAsync(AdbCommands.SetAppLinksAllowed(Text(args, "pacote"), Flag(args, "permitir")), ct);
            case "acertar_hora":
                return await RunAsync(AdbCommands.BroadcastCorujaTime(
                    OwnPackages[CorujaCleanup.CorujaPackage].Admin,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ct);
            case "botoes_navegacao": return await RunAsync(AdbCommands.EnableThreeButtonOverlay(), ct);
            case "desligar_bloqueio_ecra":
                // A pessoa aceita ficar sem bloqueio no mesmo sim da ativação.
                if (!PastPointOfNoReturn) return Refuse("só depois de tornar_administrador, que é quando a pessoa aceita ficar sem bloqueio");
                return await RunAsync(AdbCommands.DisableLockSettings(), ct);
            case "isentar_bateria": return await RunAsync(AdbCommands.DeviceIdleWhitelistAdd(OwnPackage(args)), ct);
            case "permitir_nao_incomodar": return await RunAsync(AdbCommands.NotificationAllowDnd(OwnPackage(args)), ct);
            case "ligar_familia":
                if (_family is null) return Refuse("ainda não há código da família; pede à pessoa para o colar aqui na conversa");
                var linked = await CompositeAsync(CorujaRecipeActions.ConfigureCloudAsync, ct,
                    ("url", _family.CloudUrl), ("key", _family.CloudKey), ("elderId", _family.ElderId),
                    ("component", CorujaCleanup.CorujaPackage + "/org.abueloos.os.CloudConfigReceiver"));
                _familyLinked |= linked.Ok;
                return linked;
            case "por_contactos": return await SetContactsAsync(args, ct);
            case "por_morada": return await SetHomeAsync(ct);
            case "tirar_aplicacoes": return await RemoveAppsAsync(args, ct);
            case "repor_aplicacao":
                // Só o que se desligou nesta conversa: o resto pode estar desligado de propósito.
                var back = Text(args, "pacote");
                return _changes.Any(c => c.Key == "app/" + back) ? await RunAsync(AdbCommands.Enable(back), ct)
                    : Refuse("esta aplicação não foi desligada nesta conversa");
            case "abrir_voz":
                var voice = await RunAsync(AdbCommands.OpenVoiceDownload(), ct);
                // O am devolve sucesso mesmo quando não há nada para abrir.
                return voice.Ok && voice.Text.Contains("Error", StringComparison.OrdinalIgnoreCase)
                    ? new(false, "falhou: este telemóvel não tem a página de voz da Google") : voice;
            default: return Refuse("esta ferramenta não existe aqui");
        }
    }

    private async Task<(string Model, string Region, string Installed)?> ReadSystemAsync(CancellationToken ct)
    {
        async Task<string> Prop(string name) =>
            await execute(AdbCommands.GetProp(name), 10000, null, ct) is { ExitOk: true } read ? read.Output?.Trim() ?? "" : "";
        var model = await Prop("ro.product.model");
        var region = await Prop("ro.csc.sales_code");
        var installed = await Prop("ro.build.PDA");
        if (model.Length == 0 || region.Length == 0 || installed.Length == 0) return null;
        _publicValues.Add(installed);
        return (model, region, installed);
    }

    private const string SystemUnread = "falhou: não consegui ler o modelo, o país ou a versão do sistema";

    private async Task<AgentToolResult> LookForSystemAsync(CancellationToken ct)
    {
        if (await ReadSystemAsync(ct) is not var (model, region, installed)) return new(false, SystemUnread);
        return Describe(await FindSystemAsync(model, region, installed, ct), installed);
    }

    private async Task<SamsungSystemResult> FindSystemAsync(string model, string region, string installed, CancellationToken ct)
    {
        var found = await LookForSystem!(model, region, installed, ct);
        if (found.LatestBuild.Length > 0) _publicValues.Add(found.LatestBuild);
        return found;
    }

    /// <summary>A versão é sempre a última oficial para este modelo e país, lida agora. A IA não a escolhe.</summary>
    private async Task<AgentToolResult> DownloadSystemAsync(CancellationToken ct)
    {
        if (await ReadSystemAsync(ct) is not var (model, region, installed)) return new(false, SystemUnread);
        var found = await FindSystemAsync(model, region, installed, ct);
        if (found.Outcome is not (SamsungSystemOutcome.Newer or SamsungSystemOutcome.Current))
            return Describe(found, installed) with { Ok = false };
        return await DownloadSystem!(model, region, found.Latest, ct) switch
        {
            SamsungDownloadOutcome.Ready => new(true, $"o sistema {found.LatestBuild} está neste computador e passou a verificação; o telemóvel não foi alterado"),
            SamsungDownloadOutcome.Declined => Refuse("a pessoa não quis descarregar o sistema"),
            SamsungDownloadOutcome.NoSpace => new(false, "falhou: este computador não tem espaço livre que chegue"),
            SamsungDownloadOutcome.Damaged => new(false, "falhou: um ficheiro chegou estragado e foi apagado; repetir só traz esse"),
            SamsungDownloadOutcome.Unsupported => new(false, "falhou: não sei descarregar o sistema deste modelo"),
            SamsungDownloadOutcome.Missing => new(false, ProgramIncomplete),
            _ => new(false, "falhou: a descarga não chegou ao fim; pode ser da internet deste computador. Repetir continua de onde ficou"),
        };
    }

    /// <summary>A mesma versão que se descarrega, nunca uma mais antiga. Com uma instalação a meio, continua essa.</summary>
    private async Task<AgentToolResult> InstallSystemAsync(JsonObject args, CancellationToken ct)
    {
        // Sem uma escolha clara, mantêm-se os dados.
        bool? erase = args["apagar_tudo"] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
        SamsungTarget? target = null;
        // Com o telemóvel a trabalhar outra vez, é um pedido novo e leva outro sim.
        if (!InstallPending() || PhoneReady())
        {
            if (await ReadSystemAsync(ct) is not var (model, region, installed)) return new(false, SystemUnread);
            var found = await FindSystemAsync(model, region, installed, ct);
            if (found.Outcome is not (SamsungSystemOutcome.Newer or SamsungSystemOutcome.Current))
                return Describe(found, installed) with { Ok = false };
            target = new(model, region, found.Latest, erase == true);
        }
        // Quem mudou de ideias não pode ficar com a escolha antiga sem dar por isso. Para apagar, a escolha diz-se sempre.
        else if ((erase == true) != PendingErase())
            return Refuse(PendingErase()
                ? "a instalação que ficou a meio apaga tudo. Pergunta à pessoa: para a continuar, repete com apagar_tudo a true; para manter os dados, tem de sair do modo de instalação e recomeçar"
                : "a instalação que ficou a meio mantém os dados. Para a continuar, repete com apagar_tudo a false; para apagar tudo, acaba-a primeiro e instala outra vez");
        // Ao continuar uma instalação parada a meio já não se pode dizer que nada mudou.
        var untouched = target is null ? "" : ". O telemóvel não foi alterado";
        const string stuck = "O telemóvel está no modo de instalação e não arranca sozinho. Para sair, a pessoa mantém premidos o botão de baixar o volume e o de ligar, cerca de dez segundos";
        var outcome = await InstallSystem!(target, ct);
        // Num telemóvel apagado já não há mudanças nossas para repor.
        if (outcome == SamsungInstallOutcome.Erased) _changes.Clear();
        return outcome switch
        {
            SamsungInstallOutcome.Erased => new(true, "o telemóvel recebeu o sistema todo, com a opção que apaga tudo. Falta confirmar: a depuração USB ficou desligada e daqui já não se lê a versão. O primeiro arranque pode levar um quarto de hora. Pergunta à pessoa se apareceu o ecrã de boas-vindas, e só depois dizes que ficou feito"),
            SamsungInstallOutcome.UnverifiedPhone => new(false, "falhou: não foi possível confirmar a identidade do Samsung original; a escrita não começou nesta tentativa. Verifica o aparelho e o cabo"),
            SamsungInstallOutcome.Installed => new(true, "feito e confirmado: o telemóvel arrancou e a versão lida nele é a que se instalou, com a opção que mantém os dados"),
            SamsungInstallOutcome.Declined => Refuse("a pessoa não quis instalar o sistema" + untouched),
            SamsungInstallOutcome.NoFiles => new(false, "falhou: o sistema ainda não está neste computador; descarrega-o primeiro"),
            SamsungInstallOutcome.LowBattery => new(false, $"falhou: a bateria precisa de ter pelo menos {SamsungInstall.MinBattery} %; o telemóvel não foi alterado"),
            SamsungInstallOutcome.OtherPhone => new(false, "falhou: há outro Samsung no modo de instalação ligado a este computador; a pessoa tem de o desligar do cabo" + untouched),
            SamsungInstallOutcome.WrongPhone => new(false, "falhou: o telemóvel no modo de instalação é de outro modelo; a pessoa tem de deixar ligado só o deste trabalho" + untouched),
            SamsungInstallOutcome.NoDownloadMode => new(false, "falhou: o telemóvel não entrou no modo de instalação" + untouched + ". A pessoa pode entrar à mão: desligar o telemóvel, tirar o cabo, manter premidos os dois botões de volume e ligar o cabo; no aviso, largar tudo e dar um toque curto no botão de subir o volume, sem o manter premido. Depois repete"),
            SamsungInstallOutcome.NotStarted => new(false, "falhou: a instalação não chegou a começar" + untouched + ". Podes repetir uma vez. " + stuck),
            SamsungInstallOutcome.Refused => new(false, "falhou: o telemóvel recusou este sistema; não repitas. Pode não arrancar. " + stuck),
            SamsungInstallOutcome.Interrupted => new(false, "falhou: a instalação parou a meio e o telemóvel pode não arrancar. A pessoa não o deve desligar. Pede-lhe que confirme o cabo e repete: continua sem outra pergunta"),
            SamsungInstallOutcome.OtherVersion => new(false, "falhou: o telemóvel arrancou, mas a versão lida nele não é a que se instalou"),
            SamsungInstallOutcome.Missing => new(false, ProgramIncomplete),
            _ => new(false, "falhou: a instalação acabou, mas o telemóvel ainda não respondeu. Pergunta à pessoa o que aparece no ecrã; o primeiro arranque pode demorar"),
        };
    }

    private const string ProgramIncomplete = "falhou: falta uma parte deste programa; a pessoa deve descarregar outra vez o OficinaOS Diag";

    private static AgentToolResult Describe(SamsungSystemResult found, string installed) => found.Outcome switch
    {
        SamsungSystemOutcome.Newer => new(true, $"há uma versão oficial mais nova; instalada={installed}; última={found.LatestBuild}"),
        SamsungSystemOutcome.Current => new(true, $"o telemóvel já tem a última versão oficial; instalada={installed}"),
        SamsungSystemOutcome.Unknown => new(true, $"a versão instalada não consta da lista oficial deste modelo e país, por isso não sei se há mais nova; instalada={installed}"),
        SamsungSystemOutcome.NotFound => new(true, "não há sistema oficial listado para este modelo e país"),
        SamsungSystemOutcome.Unsupported => new(false, "falhou: não sei procurar para este modelo ou país"),
        SamsungSystemOutcome.Missing => new(false, ProgramIncomplete),
        _ => new(false, "falhou: a lista oficial não respondeu; pode ser da internet deste computador"),
    };

    private CorujaFamilySetup? _family;
    private bool _familyLinked;
    private readonly List<string> _phones = [];

    // Espaços e traços de qualquer tipo, pontos, barras e parênteses, na mesma linha.
    private const string Gap = @"(?:[^\S\r\n]|[.()/\-\u2010-\u2015]){0,3}";

    // Pela ordem: português com indicativo, outro indicativo, nove algarismos e
    // o resto. Assim dois números seguidos não se colam num só, nem o «1.» de
    // uma lista entra no número.
    private static readonly Regex PhoneNumber = new(
        $@"(?<!\w)(?:(?:\+|00)?351{Gap}[29](?:{Gap}\d){{8}}|(?:\+|00)[1-9](?:{Gap}\d){{6,13}}|[2-9](?:{Gap}\d){{8}}"
        + $@"|(?!\d(?=\D){Gap}[2-9](?:{Gap}\d){{8}}(?!\w))\d(?:{Gap}\d){{6,14}})(?!\w)", RegexOptions.Compiled);

    /// <summary>
    /// O que a pessoa escreve, sem o que a IA não precisa de ver: o código da
    /// família e, numa instalação, os números de telefone. A IA recebe
    /// «[número 1]» e é por essa marca que os pede de volta ao programa.
    /// </summary>
    public string KeepPrivate(string personText)
    {
        var text = HideNames(KeepFamilyCode(personText));
        return ConfirmContacts is null ? text : PhoneNumber.Replace(text, match =>
        {
            var digits = new string(match.Value.Where(char.IsAsciiDigit).ToArray());
            var phone = match.Value[0] == '+' ? "+" + digits
                : digits.StartsWith("00", StringComparison.Ordinal) ? "+" + digits[2..]
                : digits.Length == 12 && digits.StartsWith("351", StringComparison.Ordinal) ? "+" + digits : digits;
            var index = _phones.IndexOf(phone);
            if (index < 0) { index = _phones.Count; _phones.Add(phone); }
            return $"[número {index + 1}]";
        });
    }

    /// <summary>Tapa telefones e códigos de instalação num texto que vai sair do programa.</summary>
    public static string HidePrivate(string text, string phone, string voucher) =>
        PhoneNumber.Replace(VoucherFormat.InText.Replace(FamilyCode.Replace(text, voucher), voucher), phone);

    private AgentToolResult TellTeam(JsonObject args)
    {
        if (_reports >= MaxReports) return Refuse("já contaste o suficiente nesta conversa");
        var parts = new[] { ("Falhou", "falhou"), ("Tentou", "tentei"), ("Resultou", "resultou") }
            .Select(p => (Label: p.Item1, Text: OptionalText(args, p.Item2))).Where(p => p.Text.Length > 0).ToList();
        if (parts.Count == 0) return Refuse("falta dizer o que falhou");
        var text = string.Join('\n', parts.Select(p => $"{p.Label}: {p.Text}"));
        foreach (var name in _contactNames)
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "[nome]", RegexOptions.IgnoreCase);
        ReportProblem!(_lastFailed, text);
        _reports++;
        return new(true, "registado");
    }

    private string? PhoneOf(string mark)
    {
        // Só a marca: um número escrito pela IA nunca serve.
        var match = Regex.Match(mark, @"\A\D*(\d{1,2})\D*\z");
        return match.Success && int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) is var n
            && n >= 1 && n <= _phones.Count ? _phones[n - 1] : null;
    }

    private async Task<AgentToolResult> SetContactsAsync(JsonObject args, CancellationToken ct)
    {
        if (_familyLinked) return Refuse("com a família ligada, os contactos mudam-se na aplicação Coruja Família");
        List<AgentContact> contacts = [];
        foreach (var item in args["contactos"] as JsonArray ?? [])
        {
            if (item is not JsonObject contact) return Refuse("cada contacto precisa de nome, parentesco e numero");
            var name = OptionalText(contact, "nome");
            var relation = OptionalText(contact, "parentesco");
            if (name.Length is 0 or > 40 || relation.Length > 40) return Refuse("nome em falta ou demasiado comprido");
            if (PhoneOf(OptionalText(contact, "numero")) is not { } phone)
                return Refuse($"não tenho o número de {name}; pede-o à pessoa e usa a marca [número N] que aparece na conversa");
            contacts.Add(new(name, relation, phone, contact["recebe_localizacao"] is JsonValue allowed && allowed.TryGetValue<bool>(out var yes) && yes));
            _contactNames.Add(name);
        }
        if (contacts.Count is 0 or > 20) return Refuse("são precisos entre 1 e 20 contactos");

        var mark = OptionalText(args, "urgencia");
        // Sem escolha dita, a Coruja ligava ao primeiro da lista nova sem ninguém saber.
        var off = mark.Equals("desligada", StringComparison.OrdinalIgnoreCase);
        var urgent = off ? null : contacts.FirstOrDefault(c => c.Phone == PhoneOf(mark));
        if (!off && urgent is null)
            return Refuse("falta dizer quem a Urgência chama: a marca de um destes contactos, ou desligada; se não sabes, pergunta à pessoa");
        if (!await ConfirmContacts!(contacts, urgent, ct)) return Refuse("a pessoa não confirmou os contactos; pergunta o que está errado");

        var ids = contacts.Select(_ => Guid.NewGuid().ToString()).ToList();
        var config = new JsonObject
        {
            ["contacts"] = new JsonArray(contacts.Select((c, i) => (JsonNode)new JsonObject
            {
                ["id"] = ids[i], ["name"] = c.Name, ["relation"] = c.Relation, ["phone"] = c.Phone,
                ["location_allowed"] = c.GetsLocation,
            }).ToArray()),
            ["elder"] = new JsonObject
            {
                ["show_sos_tile"] = urgent is not null,
                ["urgent_contact_id"] = urgent is null ? "" : ids[contacts.IndexOf(urgent)],
            },
        };
        var sent = await execute(AdbCommands.BroadcastCorujaConfig(
            CorujaCleanup.CorujaPackage + "/org.abueloos.os.LocalConfigReceiver", config), 20000, null, ct);
        // O am diz sempre que entregou; só a resposta da Coruja prova que guardou.
        return sent.ExitOk && (sent.Output ?? "").Contains($"applied: {contacts.Count} contacts", StringComparison.Ordinal)
            ? new(true, $"feito e confirmado pela Coruja: {contacts.Count} contactos" + (urgent is null ? ", botão Urgência desligado" : ", botão Urgência ligado")
                + (urgent is null && !contacts.Any(c => c.GetsLocation)
                    ? ". Ninguém recebe a localização: o botão Avisar a família onde estou não tem a quem avisar" : ""))
            : Failure(sent);
    }

    /// <summary>A primeira versão da Coruja que guarda a morada (3.4.2). As anteriores ignoram-na e respondem na mesma que sim.</summary>
    private const int FirstCorujaWithHome = 9;

    /// <summary>A primeira versão da Coruja que calcula ela o caminho, com o mapa no telemóvel (3.5.2).</summary>
    private const int FirstCorujaWithMaps = 14;

    // A morada ficou posta e o mapa não: outra tentativa não volta a perguntá-la.
    private AgentHome? _homeWithoutMap;

    private async Task<AgentToolResult> SetHomeAsync(CancellationToken ct)
    {
        var installed = await execute(AdbCommands.DumpsysPackage(CorujaCleanup.CorujaPackage), 15000, null, ct);
        if (CorujaUpdate.VersionCode(installed) is not { } version) return Refuse("a Coruja não está instalada, ou não se conseguiu ler a versão dela");
        if (version < FirstCorujaWithHome) return Refuse("esta versão da Coruja ainda não guarda a morada: é preciso atualizá-la primeiro");
        if (version >= FirstCorujaWithMaps && _homeWithoutMap is { } waiting) return await PutMapsAsync(waiting, ct, retry: true);
        if (await AskHome!(ct) is not { } home)
            return Refuse("a pessoa não quis pôr a morada agora; segue em frente e diz no fim que fica por pôr");
        var config = new JsonObject
        {
            ["home"] = new JsonObject
            {
                ["address"] = home.Address.Trim(), ["lat"] = home.Latitude, ["lon"] = home.Longitude,
            },
        };
        var sent = await execute(AdbCommands.BroadcastCorujaConfig(
            CorujaCleanup.CorujaPackage + "/org.abueloos.os.LocalConfigReceiver", config), 20000, null, ct);
        // A resposta do comando repete o que se mandou: não segue para a IA, porque traz a morada.
        if (!sent.ExitOk || !(sent.Output ?? "").Contains("\"applied: ", StringComparison.Ordinal))
            return new(false, "falhou: a Coruja não confirmou a morada");
        if (version >= FirstCorujaWithMaps && GetMaps is not null) return await PutMapsAsync(home, ct);
        const string done = "feito e confirmado pela Coruja: a morada ficou posta";
        return new(true, await MapsReadyAsync(ct) ? done + ", e o Google Maps, que LEVAR-ME A CASA usa, está ligado"
            : done + ". Mas não se confirmou que o Google Maps está instalado e ligado, e sem ele o botão LEVAR-ME A CASA não abre o caminho: diz isso à pessoa");
    }

    /// <summary>
    /// Leva pelo cabo o mapa das ruas à volta de casa. A Coruja só troca os que tem depois de
    /// receber e verificar todos.
    /// </summary>
    private async Task<AgentToolResult> PutMapsAsync(AgentHome home, CancellationToken ct, bool retry = false)
    {
        _homeWithoutMap = home;
        AgentToolResult Missing(string why) => new(false, "a morada ficou posta e confirmada, mas o mapa das ruas não: " + why
            + ". Sem ele, LEVAR-ME A CASA só mostra a seta. Podes tentar outra vez com por_morada, que já não pergunta a morada");
        IReadOnlyList<WalkMap> maps;
        try { maps = await GetMaps!(home, ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return Missing("não se conseguiu descarregar para o computador");
        }

        const string remote = "/data/local/tmp/coruja-maps";
        var local = Path.Combine(Path.GetTempPath(), "coruja-maps-" + Guid.NewGuid().ToString("N") + ".json");
        CopyingMaps?.Invoke(true);
        try
        {
            var list = new JsonArray([.. maps.Select(m => new JsonObject { ["file"] = m.Name, ["sha256"] = m.Sha256 })]);
            await File.WriteAllTextAsync(local, new JsonObject { ["maps"] = list }.ToJsonString(), ct);
            await execute(AdbCommands.RemoveRemoteTmpPath(remote), 20000, null, ct);
            if (!(await execute(AdbCommands.MakeRemoteTmpPath(remote), 10000, null, ct)).ExitOk) return Missing("o telemóvel não o aceitou");
            await execute(AdbCommands.ChangeRemoteTmpMode(remote, "755"), 10000, null, ct);
            foreach (var (from, name) in maps.Select(m => (m.LocalPath, m.Name)).Append((local, "config.json")))
            {
                if (!(await execute(AdbCommands.Push(from, remote + "/" + name), 600_000, null, ct)).ExitOk)
                    return Missing("a cópia pelo cabo falhou, ou o telemóvel não tem espaço");
                await execute(AdbCommands.ChangeRemoteTmpMode(remote + "/" + name, "644"), 10000, null, ct);
            }
            var sent = await execute(AdbCommands.Broadcast("org.abueloos.os.SET_LOCAL_CONFIG",
                CorujaCleanup.CorujaPackage + "/org.abueloos.os.LocalConfigReceiver", [BroadcastExtra.String("dir", remote)]), 120_000, null, ct);
            if (!sent.ExitOk || !(sent.Output ?? "").Contains($", {maps.Count} maps\"", StringComparison.Ordinal))
                return Missing("a Coruja não confirmou que o guardou");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Missing("não se conseguiu preparar a cópia");
        }
        finally
        {
            CopyingMaps?.Invoke(false);
            // Mesmo com a conversa cancelada: são dezenas de megabytes que não podem ficar no telemóvel.
            await execute(AdbCommands.RemoveRemoteTmpPath(remote), 20000, null, CancellationToken.None);
            try { File.Delete(local); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _homeWithoutMap = null;
        return new(true, "feito e confirmado pela Coruja: a morada e o mapa das ruas à volta ficaram no telemóvel. "
            + "LEVAR-ME A CASA diz o caminho a pé, passo a passo, sem internet"
            + (retry ? ". A morada é a que a pessoa já tinha dado; se ela a queria mudar, usa por_morada outra vez" : ""));
    }

    /// <summary>Sem o Google Maps ligado, LEVAR-ME A CASA não abre nada. As limpezas antigas desligavam-no.</summary>
    private async Task<bool> MapsReadyAsync(CancellationToken ct)
    {
        const string maps = AndroidProtectedPackages.GoogleMaps;
        async Task<bool?> Listed(bool disabledOnly) =>
            await execute(AdbCommands.ListPackages(disabledOnly: disabledOnly), 15000, null, ct) is { ExitOk: true } read
                ? CorujaCleanup.ParsePackageNames(read.Output ?? "").Contains(maps) : null;
        if (await Listed(disabledOnly: false) != true) return false;
        if (await Listed(disabledOnly: true) == true) await execute(AdbCommands.Enable(maps), 15000, null, ct);
        return await Listed(disabledOnly: true) == false;
    }

    private sealed record AppList(IReadOnlyDictionary<string, bool> Removable, IReadOnlySet<string> Needed, IReadOnlySet<string> On);

    /// <summary>
    /// As aplicações ligadas que a pessoa vê, mais as que se sabe que vêm a mais
    /// de fábrica, e se foram instaladas depois. Null se não se conseguiu ler.
    /// </summary>
    private async Task<AppList?> ReadAppsAsync(CancellationToken ct)
    {
        var icons = await execute(AdbCommands.QueryLauncherActivities(), 15000, null, ct);
        var all = await execute(AdbCommands.ListPackages(), 15000, null, ct);
        var off = await execute(AdbCommands.ListPackages(disabledOnly: true), 15000, null, ct);
        var user = await execute(AdbCommands.ListPackages(userOnly: true), 15000, null, ct);
        var home = await execute(AdbCommands.ResolveHomeActivity(), 10000, null, ct);
        var keyboard = await execute(AdbCommands.SettingsGet("secure", "default_input_method"), 8000, null, ct);
        var roles = await execute(AdbCommands.DumpsysRole(), 10000, null, ct);
        var phoneApp = await execute(AdbCommands.SettingsGet("secure", "dialer_default_application"), 8000, null, ct);
        var smsApp = await execute(AdbCommands.SettingsGet("secure", "sms_default_application"), 8000, null, ct);
        var listener = await execute(AdbCommands.SettingsGet("secure", "voice_recognition_service"), 8000, null, ct);
        // Sem saber o que está em uso não se sabe o que não se pode tirar. «android»
        // é a pergunta «com que aplicação?»: há vários ecrãs iniciais e nenhum escolhido.
        if (!icons.ExitOk || !all.ExitOk || !off.ExitOk || !user.ExitOk
            || AndroidAppParsing.ParseHomePackage(home.Output) is not { } launcher || launcher == "android"
            || !(keyboard.Output ?? "").Contains('/')
            || AndroidAppParsing.ParseHomePackage(keyboard.Output) is not { } input) return null;

        // Quem telefona e recebe mensagens pode ser de qualquer marca. O Android 9 não tem papéis.
        var holders = CorujaRoleParser.Parse(roles.Output ?? "").Values.SelectMany(h => h)
            .Concat(new[] { phoneApp, smsApp }.Where(r => r.ExitOk).Select(r => (r.Output ?? "").Trim())
                .Where(p => p != "null" && DeviceValidation.IsValidPackageName(p))).ToList();
        if (holders.Count == 0) return null;

        var inUse = await CorujaCleanup.ReadDynamicProtectionsAsync((command, ms, token) => execute(command, ms, null, token), ct);
        inUse.UnionWith([launcher, input, .. holders]);
        // Quem ouve a pessoa: sem ele a Coruja fala mas não percebe.
        if ((listener.Output ?? "").Contains('/') && AndroidAppParsing.ParseHomePackage(listener.Output) is { } ears) inUse.Add(ears);
        bool IsNeeded(string p) => AndroidProtectedPackages.IsNeeded(p) || CorujaCleanup.IsProtected(p, inUse)
            || p.Contains("camera", StringComparison.OrdinalIgnoreCase);

        var on = CorujaCleanup.ParsePackageNames(all.Output ?? "");
        on.ExceptWith(CorujaCleanup.ParsePackageNames(off.Output ?? ""));
        var byPerson = CorujaCleanup.ParsePackageNames(user.Output ?? "");
        var seen = CorujaCleanup.ParsePackageNames(icons.Output ?? "", componentLines: true);
        if (seen.Count == 0) return null;
        seen.UnionWith(CorujaCleanup.RemovalList);
        seen.IntersectWith(on);
        seen.RemoveWhere(p => SpywareList.Mentions(p, WatchApps()));
        return new(
            seen.Where(p => !IsNeeded(p)).Order(StringComparer.Ordinal).ToDictionary(p => p, byPerson.Contains, StringComparer.Ordinal),
            seen.Where(IsNeeded).ToHashSet(StringComparer.Ordinal), on);
    }

    private async Task<AgentToolResult> RemoveAppsAsync(JsonObject args, CancellationToken ct)
    {
        const string unread = "falhou: não consegui ler as aplicações do telemóvel; nada foi mexido";
        if (await ReadAppsAsync(ct) is not { } phone) return new(false, unread);
        List<AgentApp> apps = [];
        foreach (var item in args["aplicacoes"] as JsonArray ?? [])
        {
            if (item is not JsonObject app) return Refuse("cada aplicação precisa de nome e pacote");
            var (name, package) = (OptionalText(app, "nome"), Text(app, "pacote"));
            if (name.Length is 0 or > 60 || name.Any(char.IsControl)) return Refuse("nome em falta, demasiado comprido ou com mudanças de linha");
            if (phone.Needed.Contains(package)) return Refuse(package + " faz falta ao telemóvel; tira-a da lista e pede outra vez");
            if (!phone.Removable.TryGetValue(package, out var byPerson)) return Refuse(package + " não está nas aplicações que se podem tirar");
            if (apps.All(a => a.Package != package)) apps.Add(new(AppNames.Of(package) ?? name, package, byPerson));
        }
        if (apps.Count is 0 or > 40) return Refuse("são precisas entre 1 e 40 aplicações");
        if (!await ConfirmApps!(apps, ct)) return Refuse("a pessoa não quis tirar estas aplicações; pergunta quais ficam ou segue em frente");

        Dictionary<string, string> reasons = [];
        try
        {
            foreach (var (i, app) in apps.Index())
            {
                Removing?.Invoke((i + 1, apps.Count, app.Name));
                AgentToolResult done;
                if (app.Erases)
                {
                    var gone = await execute(AdbCommands.Uninstall(app.Package, keepData: false), 60000, null, ct);
                    done = gone.ExitOk ? Success(gone) : Failure(gone);
                }
                else done = await ChangeAsync("app/" + app.Package, AdbCommands.DisableUser(app.Package), AdbCommands.Enable(app.Package), ct);
                reasons[app.Package] = done.Text;
            }
        }
        finally { Removing?.Invoke(null); }
        // Conta o que se lê no fim, e não o que cada comando respondeu.
        if (await ReadAppsAsync(ct) is not { } after)
            return new(false, "falhou: pedi para as tirar mas não consegui confirmar; lê as aplicações outra vez");
        var left = apps.Where(a => after.On.Contains(a.Package)).Select(a => $"{a.Name} ({reasons[a.Package]})").ToList();
        return left.Count == 0 ? new(true, $"feito e confirmado: {apps.Count} aplicações")
            : new(false, $"falhou: saíram {apps.Count - left.Count}, ficaram " + string.Join(", ", left));
    }

    /// <summary>O código em qualquer sítio da frase, também entre parênteses ou aspas.</summary>
    public static readonly Regex FamilyCode = new(
        CorujaFamilySetupCode.Scheme + @":[^\s""'<>()\[\]{}«»“”]*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LooseKey = new(@"\bkey=\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// O código da família traz uma chave. Quando a pessoa o cola na conversa
    /// fica guardado aqui e o texto que segue para a IA já não o leva.
    /// </summary>
    public string KeepFamilyCode(string personText)
    {
        var kept = FamilyCode.Replace(personText, match =>
        {
            if (!CorujaFamilySetupCode.TryParse(match.Value.TrimEnd('.', ',', ';', '!', '?'), out var setup))
                return "[código da família inválido]";
            _family = setup;
            return "[código da família guardado]";
        });
        // Um código partido em duas linhas deixava a chave solta no resto.
        return LooseKey.Replace(kept, "[chave escondida]");
    }

    private async Task<AgentToolResult> ReadStateAsync(string part, CancellationToken ct)
    {
        if (part != "diagnostico" && ReadIphone is not null)
        {
            if (part is not ("bateria" or "falhas"))
                return Refuse("num iPhone só se leem em direto as partes bateria e falhas; o resto está no diagnóstico já feito. "
                    + "É assim em todos os iPhones: mexer no cabo ou desbloquear não muda isto");
            return await ReadIphone(part, ct) is { Length: > 0 } live ? new(true, Clip(live))
                : new(false, "falhou: o iPhone não respondeu; pede à pessoa para ver se está ligado por cabo e desbloqueado");
        }
        if (part != "diagnostico" && !PhoneReady())
            return Refuse("o telemóvel deste diagnóstico não está ligado e pronto; pede à pessoa para ligar o cabo e desbloqueá-lo. "
                + "Até lá só há a parte diagnostico");
        switch (part)
        {
            case "sistema":
                var text = new StringBuilder();
                foreach (var prop in new[] { "ro.product.manufacturer", "ro.product.model", "ro.build.version.release",
                             "ro.build.version.sdk", "ro.build.version.security_patch", "ro.product.cpu.abi" })
                    text.Append(prop).Append('=')
                        .AppendLine((await execute(AdbCommands.GetProp(prop), 10000, null, ct)).Output?.Trim() ?? "sem leitura");
                return new(true, text.ToString().TrimEnd());
            case "bateria": return await RunAsync(AdbCommands.DumpsysBattery(), ct);
            case "armazenamento":
                // Interpretado: os números do df em bruto parecem telefones e seguiam tapados.
                var df = await execute(AdbCommands.DfData(), 15000, null, ct);
                if (!df.ExitOk) return Failure(df);
                return CorujaCleanup.ParseDfAvailableKb(df.Output) is { } free
                    ? new(true, $"espaço livre: {free / 1024} MB") : new(false, "falhou: não consegui ler o espaço livre");
            case "memoria": return await RunAsync(AdbCommands.ReadMemInfo(), ct);
            case "aplicacoes": return await RunAsync(AdbCommands.ListPackages(userOnly: true), ct);
            case "aplicacoes_visiveis":
                if (await ReadAppsAsync(ct) is not { } apps) return new(false, "falhou: não consegui ler as aplicações");
                return new(true, string.Join('\n', apps.Removable.Select(a => a.Key
                    + (a.Value ? " (instalada depois, tirar apaga os dados)" : " (de fábrica, só se desliga)"))
                    .Append("Fazem falta e não se tiram: " + string.Join(", ", apps.Needed))));
            case "diagnostico":
                return Diagnosis?.Invoke() is { Length: > 0 } read ? new(true, Clip(read)) : Refuse("não há diagnóstico guardado deste telemóvel");
            case "voz": return await ReadVoiceAsync(ct);
            case "falhas": return await RunAsync(AdbCommands.ReadDropboxCrashCounts(), ct, 30000);
            case "componentes_que_falham": return await RunAsync(AdbCommands.ReadTombstoneProcesses(), ct, 30000);
            case "ultima_falha":
                var last = await RunAsync(AdbCommands.ReadLastTombstoneTime(), ct, 30000);
                return last.Ok ? new(true, "última falha registada, depois a hora atual do telemóvel:\n" + last.Text) : last;
            case "contas":
                // Os nomes das contas nunca chegam à IA: só quantas são.
                var accounts = await execute(AdbCommands.DumpsysAccount(), 10000, null, ct);
                var count = accounts.ExitOk ? CorujaInstallPrechecks.ParseAccountsCount(accounts.Output ?? "") : null;
                return new(count is not null, count is null
                    ? "não consegui ler quantas contas há; isto não quer dizer que não haja nenhuma"
                    : $"contas no telemóvel: {count}");
            case "administrador":
                var policy = await execute(AdbCommands.DumpsysDevicePolicy(), 10000, null, ct);
                return policy.ExitOk
                    ? new(true, "administrador: " + (CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") ?? "nenhum"))
                    : Failure(policy);
            case "papeis":
                var roles = await execute(AdbCommands.DumpsysRole(), 10000, null, ct);
                return roles.ExitOk
                    ? new(true, string.Join('\n', CorujaRoleParser.Parse(roles.Output ?? "")
                        .Where(r => r.Key is "android.app.role.HOME" or "android.app.role.DIALER"
                            or "android.app.role.CALL_SCREENING" or "android.app.role.BROWSER")
                        .Select(r => r.Key + "=" + string.Join(',', r.Value))) is { Length: > 0 } held ? held : "nenhum papel lido")
                    : Failure(roles);
            default: return Refuse("parte desconhecida");
        }
    }

    /// <summary>Com que voz o telemóvel fala, e se a Coruja se queixou de não ter nenhuma instalada.</summary>
    private async Task<AgentToolResult> ReadVoiceAsync(CancellationToken ct)
    {
        var text = new StringBuilder();
        foreach (var key in new[] { "tts_default_synth", "tts_default_locale", "voice_recognition_service" })
        {
            var value = await execute(AdbCommands.SettingsGet("secure", key), 8000, null, ct);
            text.Append(key).Append('=').AppendLine(value.ExitOk ? (value.Output ?? "").Trim() : "sem leitura");
        }
        var log = await execute(AdbCommands.LogcatTag("AbueloVoice"), 15000, null, ct);
        // O registo começa pelo dia e pela hora: «12-26 03:38:54.038 …».
        var complaint = (log.Output ?? "").Split('\n').LastOrDefault(l => l.Contains("Offline voice unavailable", StringComparison.Ordinal));
        text.Append(!log.ExitOk ? "queixas da Coruja: sem leitura"
            : complaint is null ? "queixas da Coruja: nenhuma no registo, o que não prova que fale"
            : "a Coruja não encontrou voz instalada em " + complaint[..Math.Min(14, complaint.Length)]);
        return new(true, text.ToString());
    }

    // O dumpsys de uma aplicação tem centenas de linhas; à IA interessam estas.
    private static readonly Regex PackageLines = new(
        @"versionName=|versionCode=|granted=|User 0:|firstInstallTime=|lastUpdateTime=", RegexOptions.Compiled);

    private async Task<AgentToolResult> ReadPackageAsync(string asked, CancellationToken ct)
    {
        var package = PackageOf(asked);
        var dump = await execute(AdbCommands.DumpsysPackage(package), 10000, null, ct);
        if (!dump.ExitOk) return Failure(dump);
        var output = dump.Output ?? "";
        if (!output.Contains("Package [" + package + "]", StringComparison.Ordinal))
            return new(true, asked + " não está instalada");
        return new(true, Clip(string.Join('\n', output.Split('\n')
            .Where(l => PackageLines.IsMatch(l)).Select(l => l.Trim()).Distinct())));
    }

    private async Task<AgentToolResult> ChangeSettingAsync(JsonObject args, CancellationToken ct)
    {
        var (group, key, value) = (Text(args, "grupo"), Text(args, "chave"), Text(args, "valor"));
        // A localização só se liga, e só ao instalar: é por ela que a família sabe onde a pessoa está.
        var location = group == "secure" && key == "location_mode" && value == "3"
            && ResolveArtifact is not null && !_installationEnded;
        if (!location && !WritableSettings.Contains(group + "/" + key)) return Refuse("definição fora da lista permitida");
        var before = await execute(AdbCommands.SettingsGet(group, key), 8000, null, ct);
        // Sem saber o valor anterior não havia como desfazer: não se muda.
        if (!before.ExitOk) return Failure(before);
        var old = (before.Output ?? "").Trim();
        var undo = old is "" or "null" ? AdbCommands.SettingsDelete(group, key) : AdbCommands.SettingsPut(group, key, old);
        return await ChangeAsync(group + "/" + key, AdbCommands.SettingsPut(group, key, value), undo, ct);
    }

    private async Task<AgentToolResult> ChangeAppOpAsync(JsonObject args, CancellationToken ct)
    {
        var (package, op, mode) = (Text(args, "pacote"), Text(args, "operacao"), Text(args, "modo"));
        // Nas aplicações dos outros só se calam ou repõem avisos.
        var allowed = OwnPackages.ContainsKey(package) && ResolveArtifact is not null
            ? OwnAppOps.Contains(op)
            : op == "POST_NOTIFICATION" && mode is "ignore" or "default";
        if (!allowed) return Refuse("operação fora da lista permitida");
        var before = await execute(AdbCommands.AppOpsGet(package, op), 8000, null, ct);
        if (!before.ExitOk) return Failure(before);
        // Sem linha própria, a aplicação está no valor por omissão.
        var old = Regex.Match(before.Output ?? "", @"^\s*" + Regex.Escape(op) + @":\s*(allow|ignore|deny|default|foreground)\b",
            RegexOptions.Multiline);
        var previous = old.Success ? old.Groups[1].Value : "default";
        return await ChangeAsync(package + "/" + op, AdbCommands.AppOpsSet(package, op, mode),
            AdbCommands.AppOpsSet(package, op, previous), ct);
    }

    private async Task<AgentToolResult> SetOwnerAsync(string component, CancellationToken ct)
    {
        if (ConfirmOwner is null || !await ConfirmOwner(ct))
            return Refuse("a pessoa não confirmou este passo");
        // Não se usa a ação da receita: essa desinstala a aplicação quando o
        // Android recusa, e aqui ela já podia existir com dados da pessoa.
        OwnerAttempted = true;
        var dpm = await execute(AdbCommands.SetDeviceOwner(component), 30000, null, ct);
        var policy = await execute(AdbCommands.DumpsysDevicePolicy(), 10000, null, ct);
        if (CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") == component.Split('/')[0])
        {
            PastPointOfNoReturn = true;
            return new(true, "feito e confirmado");
        }
        if (dpm.Rejected || dpm.TimedOut) return Failure(dpm);
        return new(false, "falhou: a aplicação não ficou administradora e continua instalada\n"
            + Clip(((dpm.StandardOutput ?? "") + "\n" + dpm.StandardError).Trim()));
    }

    private async Task<AgentToolResult> ChangeAsync(string key, DeviceCommand command, DeviceCommand undo, CancellationToken ct)
    {
        var result = await execute(command, 15000, new DeviceAuditUndo(undo.Id, undo.AuditArguments), ct);
        // Mesmo sem resposta o comando pode ter entrado: guarda-se o desfazer.
        // Vale o primeiro, que é o que traz o valor de origem.
        if (!result.Rejected && _changes.All(c => c.Key != key)) _changes.Add(new(key, undo));
        return result.ExitOk ? Success(result) : Failure(result);
    }

    private async Task<AgentToolResult> RunAsync(DeviceCommand command, CancellationToken ct, int timeoutMs = 15000)
    {
        // Última rede: nada sem volta passa por aqui sem confirmação própria.
        if (command.Risk == DeviceRisk.Destrutivo) return Refuse("este passo precisa da confirmação da pessoa");
        var result = await execute(command, timeoutMs, null, ct);
        return result.ExitOk ? Success(result) : Failure(result);
    }

    private async Task<AgentToolResult> CompositeAsync(
        Func<string, IReadOnlyDictionary<string, JsonElement>, RecipeActionContext, CancellationToken, Task<DeviceExecResult>> action,
        CancellationToken ct, params (string Key, string Value)[] values)
    {
        var result = await action("", values.ToDictionary(v => v.Key, v => JsonSerializer.SerializeToElement(v.Value)),
            new RecipeActionContext { ExecuteCommand = (command, ms, token) => execute(command, ms, null, token) }, ct);
        return result.ExitOk ? new(true, "feito e confirmado") : Failure(result);
    }

    private AgentToolResult Success(DeviceExecResult result) =>
        new(true, (result.Output ?? "").Trim() is { Length: > 0 } text ? Clip(text) : "feito");

    private AgentToolResult Failure(DeviceExecResult result)
    {
        if (result.Rejected) return Refuse(result.RejectReason ?? "recusado");
        if (result.TimedOut) return new(false, "falhou: o telemóvel não respondeu a tempo");
        var text = ((result.StandardOutput ?? "") + "\n" + result.StandardError).Trim();
        return new(false, "falhou: " + (text.Length > 0 ? Clip(text) : "sem mensagem do telemóvel"));
    }

    private static AgentToolResult Refuse(string reason) => new(false, "recusado pelo programa: " + reason);

    // As apps de vigilância saem antes do corte: um nome cortado a meio já não se reconhecia.
    private string Clip(string text)
    {
        if (text.Length <= MaxOutput) return text;
        text = SpywareList.WithoutMentions(text, Hidden);
        return text.Length <= MaxOutput ? text : text[..MaxOutput] + "\n(cortado)";
    }

    private static string OwnPackage(JsonObject args)
    {
        var package = Text(args, "pacote");
        return OwnPackages.ContainsKey(package) ? package : throw new ArgumentException("só nas aplicações da OficinaOS");
    }

    private static string Text(JsonObject args, string key) =>
        args[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text : throw new ArgumentException("falta o campo " + key);

    /// <summary>Os botões da resposta. Um que não caiba num botão tira-os todos: metade das escolhas enganava.</summary>
    private static IReadOnlyList<string> Answers(JsonObject args)
    {
        var answers = (args["respostas"] as JsonArray ?? [])
            .Select(a => a is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "").Distinct().ToList();
        return answers.Count <= 3 && answers.All(a => a.Length is > 0 and <= 30 && !a.Any(char.IsControl)) ? answers : [];
    }

    private static string OptionalText(JsonObject args, string key) =>
        args[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";

    private static bool Flag(JsonObject args, string key) =>
        args[key] is JsonValue value && value.TryGetValue<bool>(out var flag)
            ? flag : throw new ArgumentException("falta o campo " + key);

    private static int Number(JsonObject args, string key) =>
        args[key] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number : throw new ArgumentException("falta o campo " + key);
}
