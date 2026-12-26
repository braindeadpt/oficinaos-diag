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
    // A conversa que ficou aberta depois da instalação, e o telemóvel dela.
    private (string DeviceId, AgentSession Session)? _talk;

    private void InitializeAgent()
    {
        AssistantScreen.InstallAsked += async (_, text) => await RunCorujaAgentAsync(text);
        AssistantScreen.StopRequested += (_, _) => _agentStop?.Cancel();
        AssistantScreen.Continued += async (_, text) => await ContinueAgentAsync(text);
        InstallScreen.InstallRequested += async (_, voucher) => await InstallFromButtonAsync(voucher);
    }

    /// <summary>O botão do ecrã Instalar é o mesmo pedido, feito sem escrever.</summary>
    private async Task InstallFromButtonAsync(string? voucher)
    {
        if (_busy || _agentStop is not null) return;
        var request = L10n.T("agent.install.ask");
        OpenAssistant();
        AssistantScreen.PersonSaid(request);
        await RunCorujaAgentAsync(request, voucher);
    }

    /// <summary>Fechar a janela a meio para o agente primeiro, para a licença ficar tratada.</summary>
    private bool StopAgentBeforeClosing()
    {
        if (_agentStop is null) return false;
        _closeAfterAgent = true;
        _agentStop.Cancel();
        return true;
    }

    private Task RunCorujaAgentAsync(string request, string? voucher = null) =>
        RunAgentAsync((target, report, ct) =>
        {
            CloseTalk();
            return InstallCorujaWithAgentAsync(target, report, request, voucher, ct);
        });

    /// <summary>Dúvidas e mudanças depois de instalar: a mesma conversa, com as mesmas ferramentas.</summary>
    private Task ContinueAgentAsync(string text) => RunAgentAsync(async (target, _, ct) =>
    {
        if (_talk is not { } talk || !DeviceIds.Same(talk.DeviceId, target.Id))
        {
            AssistantScreen.AgentSaid(L10n.T("agent.connect"));
            return;
        }
        var end = await talk.Session.RunAsync(text, ct);
        if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
        if (end != AgentEnd.ServerFailed) return;
        var error = AgentErrorKey(talk.Session.LastError);
        AssistantScreen.AgentSaid(L10n.T(error == "agent.err.expired" ? "agent.talk.expired" : error));
        if (error == "agent.err.expired") CloseTalk();
    });

    private void CloseTalk()
    {
        _talk = null;
        AssistantScreen.Listening = false;
    }

    private async Task RunAgentAsync(Func<DetectedDevice, DeviceReport, CancellationToken, Task> work)
    {
        if (_agentStop is not null) return;
        if (_busy)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.wait"));
            return;
        }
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
        RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = InstallScreen.IsEnabled = false;
        AssistantScreen.BeginAgent();
        try
        {
            await work(target, _report, stop.Token);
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
            RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = InstallScreen.IsEnabled = true;
            _agentStop = null;
            _busy = false;
            UpdateAiButtons();
            if (_closeAfterAgent) _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private async Task InstallCorujaWithAgentAsync(
        DetectedDevice target, DeviceReport report, string request, string? voucher, CancellationToken ct)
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
        if (token is null && voucher is null)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.voucher"));
            voucher = (await AssistantScreen.NextMessageAsync([], ct)).Trim();
            // Uma frase não é um código: não sai do computador.
            while (!VoucherFormat.IsValidOrEmpty(voucher))
            {
                AssistantScreen.AgentSaid(L10n.T("agent.voucher.format"));
                voucher = (await AssistantScreen.NextMessageAsync([], ct)).Trim();
            }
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
            // Só volta quando se leu que a Coruja não ficou administradora.
            if (!completed) await AbortInstallQuietlyAsync(claim);
        }
        if (_talk is null) return;
        if (!completed) { _talk = null; return; }
        AssistantScreen.Listening = true;
        AssistantScreen.AgentSaid(L10n.T("agent.talk.open"));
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
            ConfirmContacts = (contacts, urgent, token) => OnScreen(() => AssistantScreen.ConfirmAsync(
                L10n.F("agent.confirm.contacts", string.Join('\n', contacts.Select(c =>
                    c.Relation.Length == 0 ? $"{c.Name}: {c.Phone}" : $"{c.Name} ({c.Relation}): {c.Phone}")))
                + "\n" + (urgent is null ? L10n.T("agent.confirm.nourgent") : L10n.F("agent.confirm.urgent", urgent.Name)), token)),
            ConfirmApps = (apps, token) => OnScreen(async () =>
            {
                var question = AppsQuestion(apps);
                if (!await AssistantScreen.ConfirmAsync(question, token)) return false;
                // A pergunta some com o sim: a lista fica na conversa, para se saber o que saiu.
                AssistantScreen.AgentSaid(question);
                return true;
            }),
            Diagnosis = DiagnosisForAgent,
            AskPerson = (text, answers, token) => OnScreen(() =>
            {
                AssistantScreen.AgentSaid(text);
                return AssistantScreen.NextMessageAsync(answers, token);
            }),
            ResolveArtifact = async (id, token) =>
            {
                var entry = claim.License.Artifacts.FirstOrDefault(a => a.Id == id)
                    ?? throw new InvalidOperationException("artefacto fora desta instalação");
                try { return await artifacts.ResolveAsync(entry, token); }
                catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException)
                {
                    // O erro completo traz o endereço: fica no registo local e não segue para a IA.
                    OficinaDiag.Log.AppLog.Write("agente: descarga falhou (" + ex.GetType().Name + ")");
                    throw new InvalidOperationException("não consegui descarregar o ficheiro; vê a ligação à Internet", ex);
                }
                catch (ArtifactStoreException ex)
                {
                    OficinaDiag.Log.AppLog.Write("agente: ficheiro recusado (" + ex.Reason + ")");
                    throw new InvalidOperationException("o ficheiro não passou na verificação de segurança; não o instales", ex);
                }
            },
        };
        var job = new AgentJobRequest("install", "coruja", ProfileName(), L10n.Current, tools.Names,
            claim.ShopToken, claim.Voucher, claim.License.InstallId);
        var session = new AgentSession(tools, (messages, senha, token) => _cloud.AgentTurnAsync(job, messages, senha, token),
            AgentSecrets(serial));
        _talk = (serial, session);
        session.Said += AssistantScreen.AgentSaid;
        session.Working += call => AssistantScreen.AgentStep("agent.tool." + call.Name);
        // Só o nome do passo e o resultado: o que se disse na conversa não vai para o registo.
        session.Worked += (name, ok, took) => OficinaDiag.Log.AppLog.Write(
            $"agente: {name} {(ok ? "feito" : "falhou")} em {took.TotalSeconds:0.0} s");
        var started = System.Diagnostics.Stopwatch.StartNew();
        OficinaDiag.Log.AppLog.Write("agente: instalação começou");

        try
        {
            var text = request;
            while (true)
            {
                var end = await session.RunAsync(text, ct);
                if (end == AgentEnd.Finished) break;
                if (end == AgentEnd.ServerFailed) AssistantScreen.AgentSaid(L10n.T(AgentErrorKey(session.LastError)));
                if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
                text = await AssistantScreen.NextMessageAsync([], ct);
            }
        }
        catch (Exception ex) when (tools.OwnerAttempted)
        {
            // A Coruja pode já mandar no telemóvel: parar ou falhar agora não a
            // tira, e é a leitura final que decide o que acontece à licença.
            if (ex is not OperationCanceledException)
                OficinaDiag.Log.AppLog.Write("agente: falhou depois de ativar (" + ex.GetType().Name + ")");
            AssistantScreen.AgentSaid(L10n.T(ex is OperationCanceledException ? "agent.stopped" : "agent.error"));
        }
        finally
        {
            OficinaDiag.Log.AppLog.Write(
                $"agente: instalação acabou ({session.Outcome ?? "sem conclusão"}), {session.Rounds} voltas em {started.Elapsed.TotalMinutes:0.0} min");
        }
        return await CloseInstallAsync(claim, exec, serial, sdk, tools.OwnerAttempted, ct);
    }

    /// <summary>
    /// A palavra final é das leituras do programa e não da IA: só conta como
    /// instalada com a Coruja administradora, e diz-se o que faltar.
    /// </summary>
    /// <returns>Falso só quando a licença deve voltar.</returns>
    private async Task<bool> CloseInstallAsync(CorujaInstallClaim claim, DeviceExec exec, string serial, int sdk,
        bool ownerAttempted, CancellationToken ct)
    {
        const string package = CorujaInstallPrechecks.CorujaPackage;
        var policy = await exec.ExecuteAsync(serial, AdbCommands.DumpsysDevicePolicy(), 10000);
        // Sem leitura não se sabe se ficou ativa: nem se devolve nem se dá por feita.
        while (ownerAttempted && (!policy.ExitOk || string.IsNullOrWhiteSpace(policy.Output)))
        {
            if (!await AskToRetryAsync("agent.verify.unread", ct))
            {
                AssistantScreen.AgentSaid(L10n.T("agent.verify.unknown"));
                return true;
            }
            policy = await exec.ExecuteAsync(serial, AdbCommands.DumpsysDevicePolicy(), 10000);
        }
        if (CorujaInstallPrechecks.ParseDeviceOwnerPackage(policy.Output ?? "") != package)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.verify.notinstalled"));
            return false;
        }

        var home = true;
        if (sdk >= 29)
        {
            var roles = await exec.ExecuteAsync(serial, AdbCommands.DumpsysRole(), 10000);
            home = CorujaRoleParser.HasHolder(CorujaRoleParser.Parse(roles.Output ?? ""), "android.app.role.HOME", package);
        }
        AssistantScreen.AgentSaid(L10n.T(home ? "agent.verify.ok" : "agent.verify.nohome"));

        var dump = await exec.ExecuteAsync(serial, AdbCommands.DumpsysPackage(package), 10000);
        var version = CorujaCompletionBuilder.ResolveInstalledVersion(
            CorujaCompletionBuilder.ParseVersionName(dump.Output), claim.License.Artifacts).VersionToReport;
        while (true)
        {
            var result = await _cloud.CompleteInstallAsync(
                claim.License.InstallId ?? "", version, null, claim.ShopToken, claim.Voucher);
            if (result.Ok) return true;
            OficinaDiag.Log.AppLog.Write("agente: a conclusão não chegou ao servidor (" + result.ErrorCode + ")");
            if (result.ErrorCode != "network" || !await AskToRetryAsync("agent.license.retry", ct))
            {
                AssistantScreen.AgentSaid(L10n.T("coruja.err.complete"));
                return true;
            }
        }
    }

    /// <summary>Pede à pessoa que resolva e avise. Falso se ela parou o trabalho.</summary>
    private async Task<bool> AskToRetryAsync(string key, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        AssistantScreen.AgentSaid(L10n.T(key));
        try
        {
            await AssistantScreen.NextMessageAsync([L10n.T("agent.done")], ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Uma lista só: o que se desliga e pode voltar, e o que se apaga com os dados.</summary>
    private static string AppsQuestion(IReadOnlyList<AgentApp> apps)
    {
        // Fora da lista do programa, o nome é escrito pela IA: o pacote ao lado diz a verdade se ela se enganar.
        string List(bool erases) => string.Join('\n', apps.Where(a => a.Erases == erases).Select(a =>
            _profile != UserProfile.Tecnico && AppNames.Of(a.Package) is not null ? a.Name : $"{a.Name} ({a.Package})"));
        return string.Join("\n\n", new[] { ("agent.confirm.apps.off", List(false)), ("agent.confirm.apps.erase", List(true)) }
            .Where(p => p.Item2.Length > 0).Select(p => L10n.F(p.Item1, p.Item2)));
    }

    /// <summary>As medições do último diagnóstico, sem a identidade do aparelho nem de quem o usa.</summary>
    private string DiagnosisForAgent() => _report is null ? "" : string.Join('\n', _report.Results
        .Where(r => !r.Key.StartsWith("identity.", StringComparison.OrdinalIgnoreCase)
            && r.Key is not ("security.accounts" or "device.wifi" or "device.bluetooth" or "device.sim")
            && r.Value.Status != "unavailable")
        .Select(r => $"{r.Key}: {r.Value.Status}; {r.Value.Value}"));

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
