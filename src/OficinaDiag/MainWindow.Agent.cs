using System.Net.Http;
using System.Text.Json;
using OficinaDiag.Agent;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;

namespace OficinaDiag;

/// <summary>
/// «Instala a Coruja»: a IA conduz a instalação na conversa. Aqui reserva-se a
/// licença, verificam-se os ficheiros, dão-se as ferramentas ao agente e
/// confirma-se no fim, com leituras do programa, o que ficou mesmo feito.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource? _agentStop;
    private bool _closeAfterAgent;

    private void InitializeAgent()
    {
        AssistantScreen.InstallAsked += async (_, text) => await RunCorujaAgentAsync(text);
        AssistantScreen.StopRequested += (_, _) => _agentStop?.Cancel();
    }

    /// <summary>Fechar a janela a meio para o agente primeiro, para a licença ficar tratada.</summary>
    private bool StopAgentBeforeClosing()
    {
        if (_agentStop is null) return false;
        _closeAfterAgent = true;
        _agentStop.Cancel();
        return true;
    }

    private async Task RunCorujaAgentAsync(string request)
    {
        if (_busy || _agentStop is not null) return;
        var target = _current;
        if (!CanUseDevice || target?.Kind != DeviceKind.Android || _report is null)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.connect"));
            return;
        }
        using var stop = new CancellationTokenSource();
        _agentStop = stop;
        _busy = true;
        UpdateAiButtons();
        RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = false;
        AssistantScreen.BeginAgent();
        try
        {
            await InstallCorujaWithAgentAsync(target, _report, request, stop.Token);
        }
        catch (OperationCanceledException)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.stopped"));
        }
        catch (Exception ex)
        {
            OficinaDiag.Log.AppLog.Write("agente: interrompido (" + ex.GetType().Name + ")");
            AssistantScreen.AgentSaid(L10n.T("agent.error"));
        }
        finally
        {
            AssistantScreen.EndAgent();
            RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = true;
            _agentStop = null;
            _busy = false;
            UpdateAiButtons();
            if (_closeAfterAgent) _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private async Task InstallCorujaWithAgentAsync(
        DetectedDevice target, DeviceReport report, string request, CancellationToken ct)
    {
        var serial = target.Id.TrimEnd('!');
        var exec = new DeviceExec(_adbPath);
        var precheck = await CorujaInstallPrechecks.RunAsync(exec, serial, ct);
        // Contas ainda se resolvem na conversa; o resto não tem volta a dar.
        if (!precheck.Ok && precheck.ErrorKey != "coruja.precheck.accounts")
        {
            AssistantScreen.AgentSaid(L10n.T(precheck.ErrorKey ?? "coruja.err.nodevice"));
            return;
        }

        var token = _config.GetShopToken();
        string? voucher = null;
        if (token is null)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.voucher"));
            voucher = (await AssistantScreen.NextMessageAsync(action: false, ct)).Trim();
        }

        var model = string.IsNullOrWhiteSpace(report.Device.Model) ? target.Label : report.Device.Model;
        AssistantScreen.AgentStep("agent.step.license");
        var claimed = await _cloud.ClaimInstallAsync("coruja", RecipeDeviceKey.Compute("coruja", serial, model),
            DiagVersionText(), token, voucher, ct);
        if (claimed.Claim is not { } claim)
        {
            AssistantScreen.AgentSaid(L10n.T(CorujaClaimErrorKey(claimed.ErrorCode)));
            return;
        }

        var completed = false;
        try
        {
            using var artifacts = new ArtifactStore();
            if (VerifyCatalog(claim) is { } problem)
            {
                AssistantScreen.AgentSaid(L10n.T(problem));
                return;
            }
            completed = await ConverseAsync(claim, artifacts, exec, serial, precheck.Sdk ?? 28, request, ct);
        }
        finally
        {
            // Sem a Coruja administradora a instalação não valeu: a licença volta.
            if (!completed) await AbortInstallQuietlyAsync(claim);
        }
    }

    /// <summary>A receita assinada continua a ser a prova de que os ficheiros são os nossos.</summary>
    private static string? VerifyCatalog(CorujaInstallClaim claim)
    {
        if (claim.License.RecipeEnvelope is not { } envelope) return "install.catalog.recipe";
        try
        {
            var recipe = SignedRecipeLoader.LoadSigned(JsonSerializer.Serialize(new
            {
                keyId = envelope.KeyId,
                manifest = envelope.Manifest,
                sig = envelope.Sig,
            }), expectedProduct: "coruja");
            var catalog = InstallCatalogPreflightChecker.Validate(recipe, claim.License);
            return catalog.Ok ? null : catalog.MessageKey ?? "install.catalog.recipe";
        }
        catch (Exception ex) when (ex is RecipeSignatureException or RecipeValidationException)
        {
            OficinaDiag.Log.AppLog.Write("agente: receita recusada: " + ex.Message);
            return "install.catalog.recipe";
        }
    }

    /// <summary>Conversa e trabalha até acabar. Devolve verdade quando a licença ficou usada.</summary>
    private async Task<bool> ConverseAsync(CorujaInstallClaim claim, ArtifactStore artifacts, DeviceExec exec,
        string serial, int sdk, string request, CancellationToken ct)
    {
        var tools = new AgentToolbox((command, ms, undo, token) => exec.ExecuteAsync(serial, command, ms, token, undo))
        {
            ConfirmOwner = token => OnScreen(() => AssistantScreen.ConfirmAsync(L10n.T("agent.confirm.owner"), token)),
            AskPerson = (text, token) => OnScreen(() =>
            {
                AssistantScreen.AgentSaid(text);
                return AssistantScreen.NextMessageAsync(action: true, token);
            }),
            ResolveArtifact = async (id, token) =>
            {
                var entry = claim.License.Artifacts.FirstOrDefault(a => a.Id == id)
                    ?? throw new InvalidOperationException("artefacto fora desta instalação");
                try { return await artifacts.ResolveAsync(entry, token); }
                catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException)
                {
                    throw new InvalidOperationException("não consegui descarregar o ficheiro: " + ex.Message, ex);
                }
            },
        };
        var job = new AgentJobRequest("install", "coruja", ProfileName(), L10n.Current, tools.Names,
            claim.ShopToken, claim.Voucher, claim.License.InstallId);
        var session = new AgentSession(tools, (messages, senha, token) => _cloud.AgentTurnAsync(job, messages, senha, token),
            AgentSecrets(serial));
        session.Said += AssistantScreen.AgentSaid;
        session.Working += call => AssistantScreen.AgentStep("agent.tool." + call.Name);

        try
        {
            var text = request;
            while (true)
            {
                var end = await session.RunAsync(text, ct);
                if (end == AgentEnd.Finished) break;
                if (end == AgentEnd.ServerFailed) AssistantScreen.AgentSaid(L10n.T(AgentErrorKey(session.LastError)));
                if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
                text = await AssistantScreen.NextMessageAsync(action: false, ct);
            }
        }
        catch (Exception ex) when (tools.PastPointOfNoReturn)
        {
            // A Coruja já manda no telemóvel: parar ou falhar agora não a tira,
            // e a licença tem de ficar registada como usada.
            if (ex is not OperationCanceledException)
                OficinaDiag.Log.AppLog.Write("agente: falhou depois de ativar (" + ex.GetType().Name + ")");
            AssistantScreen.AgentSaid(L10n.T(ex is OperationCanceledException ? "agent.stopped" : "agent.error"));
        }
        return await CloseInstallAsync(claim, exec, serial, sdk);
    }

    /// <summary>
    /// A palavra final é das leituras do programa e não da IA: só conta como
    /// instalada com a Coruja administradora, e diz-se o que faltar.
    /// </summary>
    private async Task<bool> CloseInstallAsync(CorujaInstallClaim claim, DeviceExec exec, string serial, int sdk)
    {
        const string package = CorujaInstallPrechecks.CorujaPackage;
        var policy = await exec.ExecuteAsync(serial, AdbCommands.DumpsysDevicePolicy(), 10000);
        if (CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") != package)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.verify.notinstalled"));
            return false;
        }
        var dump = await exec.ExecuteAsync(serial, AdbCommands.DumpsysPackage(package), 10000);
        var version = CorujaCompletionBuilder.ResolveInstalledVersion(
            CorujaCompletionBuilder.ParseVersionName(dump.Output), claim.License.Artifacts).VersionToReport;
        var result = await _cloud.CompleteInstallAsync(
            claim.License.InstallId ?? "", version, null, claim.ShopToken, claim.Voucher);
        if (!result.Ok) OficinaDiag.Log.AppLog.Write("agente: a conclusão não chegou ao servidor (" + result.ErrorCode + ")");

        var home = true;
        if (sdk >= 29)
        {
            var roles = await exec.ExecuteAsync(serial, AdbCommands.DumpsysRole(), 10000);
            home = CorujaRoleParser.HasHolder(CorujaRoleParser.Parse(roles.Output ?? ""), "android.app.role.HOME", package);
        }
        AssistantScreen.AgentSaid(L10n.T(home ? "agent.verify.ok" : "agent.verify.nohome"));
        return true;
    }

    private Task<T> OnScreen<T>(Func<Task<T>> show) => Dispatcher.InvokeAsync(show).Task.Unwrap();

    private string ProfileName() => _profile switch
    {
        UserProfile.Particular => "particular",
        UserProfile.Tecnico => "tecnico",
        _ => "balcao",
    };

    /// <summary>Tudo o que identifica este aparelho e nunca pode seguir para a IA.</summary>
    private List<string?> AgentSecrets(string serial)
    {
        string? Read(string key) => _report?.Results.TryGetValue(key, out var item) == true ? item.Value : null;
        return [serial, _report?.Device.Serial, Read("identity.imei"), Read("identity.iccid"),
            Read("device.wifi"), Read("device.bluetooth")];
    }

    private static string AgentErrorKey(string? code) => code switch
    {
        "network" => "agent.err.network",
        "JOB_INVALID" or "JOB_TOO_LONG" or "CONVERSATION_TOO_LONG" => "agent.err.expired",
        _ => "agent.err.busy",
    };
}
