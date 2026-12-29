using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OficinaDiag.Agent;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Profiles;
using OficinaDiag.Recipes;

namespace OficinaDiag;

/// <summary>
/// O que se escreve ao assistente. «Instala a Coruja»: a IA conduz a instalação
/// na conversa. «Atualiza a Coruja»: faz o programa. O resto é conversa com a IA
/// sobre este telemóvel. Aqui reserva-se a licença, verificam-se os ficheiros, dão-se as ferramentas ao agente e
/// confirma-se no fim, com leituras do programa, o que ficou mesmo feito.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource? _agentStop;
    // Os telemóveis onde se leu a Coruja ativa depois do diagnóstico de cada um.
    private readonly HashSet<string> _corujaActiveOn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CorujaFound> _corujaFound = new(StringComparer.OrdinalIgnoreCase);
    private bool _closeAfterAgent;
    // A conversa que ficou aberta, o telemóvel dela, se nasceu de uma instalação e a loja que a paga.
    private (string? DeviceId, AgentSession Session, bool Install, string? Shop)? _talk;

    /// <summary>O telemóvel aceita leituras e mudanças. Não olha para <c>_busy</c>: durante a conversa é o agente que o tem.</summary>
    private bool AndroidReady => MatchesReport && _current is { State: "ready", Kind: DeviceKind.Android };
    private bool IphoneReady => MatchesReport && _current is { State: "ready", Kind: DeviceKind.Ios };

    private void InitializeAgent()
    {
        AssistantScreen.Asked += async (_, text) => await AnswerAsync(text);
        StateScreen.WatchServiceRequested += async (_, _) => await RunWatchServiceAsync();
        AssistantScreen.StopRequested += (_, _) => _agentStop?.Cancel();
        InstallScreen.InstallRequested += async (_, voucher) => await FromButtonAsync("agent.install.ask", request => RunCorujaAgentAsync(request, voucher));
        InstallScreen.UpdateRequested += async (_, _) => await FromButtonAsync("install.update", _ => UpdateCorujaAsync(ask: false));
        AssistantScreen.CorujaUpdateRequested += async (_, _) => await FromButtonAsync("install.update", _ => UpdateCorujaAsync(ask: false));
    }

    private Task AnswerAsync(string text)
    {
        if (AgentIntent.IsCorujaUpdate(text)) return UpdateCorujaAsync(ask: !AgentIntent.IsOrder(text));
        // Acabada a instalação, «instala outra vez» trata-se na mesma conversa, sem outro código.
        if (_talk is { Install: true }) return ContinueAgentAsync(text);
        if (AgentIntent.IsCorujaInstall(text)) return RunCorujaAgentAsync(text);
        // Ligar ou desligar uma loja muda quem paga: começa outra conversa.
        if (_talk is { } talk && talk.Shop != _config.GetShopToken()) CloseTalk();
        return _talk is null ? AskAiAsync(text) : ContinueAgentAsync(text);
    }

    /// <summary>O pedido feito na Bancada, até a leitura que começa a seguir ficar com ele.</summary>
    private string? _askAfterReading;

    private void AskFromWorkbench(string text)
    {
        text = text.Trim();
        if (text.Length == 0) { WorkbenchQuestion.Focus(); return; }
        if (_busy || _agentStop is not null || _scanConsentOpen || EntradaEmCurso)
        {
            NotifyUser(L10n.T("agent.wait"));
            return;
        }
        WorkbenchQuestion.Clear();
        // Sem a leitura deste telemóvel a IA não tinha em que se basear.
        if (!MatchesReport && _current is { State: "ready" })
        {
            _askAfterReading = text;
            StartReading();
            if (_askAfterReading is null) return;
            // A leitura não chegou a começar: o pedido volta para a caixa.
            _askAfterReading = null;
            WorkbenchQuestion.Text = text;
        }
        else AskAssistant(text);
    }

    private void AskAssistant(string text)
    {
        _manualTools = false;
        AssistantScreen.Say(text);
        OpenAssistant();
        LayoutAssistant();
    }

    private void WorkbenchAsk_Click(object sender, RoutedEventArgs e) => AskFromWorkbench(WorkbenchQuestion.Text);

    private void WorkbenchQuestion_TextChanged(object sender, TextChangedEventArgs e) =>
        WorkbenchQuestionHint.Visibility = WorkbenchQuestion.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void WorkbenchQuestion_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        AskFromWorkbench(WorkbenchQuestion.Text);
    }

    private void ShowWorkbenchExamples()
    {
        WorkbenchExamples.Children.Clear();
        foreach (var key in new[] { "assistant.topic.batterydrain.shop", "assistant.topic.slow.shop", "workbench.ask.restarts" })
        {
            var example = new Button
            {
                Content = L10n.T(key),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 8),
                FontWeight = FontWeights.Normal,
            };
            example.SetResourceReference(StyleProperty, "TermButton");
            example.Click += (_, _) => AskFromWorkbench(L10n.T(key));
            WorkbenchExamples.Children.Add(example);
        }
    }

    /// <summary>Um botão é o mesmo pedido, feito sem escrever.</summary>
    private async Task FromButtonAsync(string requestKey, Func<string, Task> run)
    {
        if (_busy || _agentStop is not null) return;
        var request = L10n.T(requestKey);
        OpenAssistant();
        AssistantScreen.PersonSaid(request);
        await run(request);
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
        RunAgentAsync(needsPhone: true, (report, ct) =>
            InstallCorujaWithAgentAsync(_current!, report, request, voucher, ct));

    /// <summary>Uma versão nova por cima da que lá está: sem código, sem IA e sem perder nada.</summary>
    private Task UpdateCorujaAsync(bool ask) => RunAgentAsync(needsPhone: true,
        async (_, ct) =>
        {
            // Atualizar nunca leva a gastar um código: só se diz como instalar de novo.
            if (await UpdateCorujaOnPhoneAsync(_current!.Id.TrimEnd('!'), ask, ct)
                is CorujaUpdateOutcome.UpToDate or CorujaUpdateOutcome.InstallFailed or CorujaUpdateOutcome.NotConfirmed)
                AssistantScreen.AgentSaid(L10n.T("agent.reinstall.how"));
        });

    /// <summary>
    /// Acabada a leitura, diz-se se o telemóvel tem a Coruja e se há uma mais
    /// nova. Não depende dos passos, que se podem saltar. O servidor só recebe
    /// a impressão digital do ficheiro da Coruja.
    /// </summary>
    private async Task LookForCorujaAsync()
    {
        if (!AndroidReady || _report is not { } report) return;
        var serial = _reportDeviceId!.TrimEnd('!');
        var found = await CorujaUpdate.FindAsync(
            (command, ms, ct) => _deviceExec.ExecuteAsync(serial, command, ms, ct),
            (sha, ct) => _cloud.CheckAppUpdateAsync("coruja", sha, ct), CancellationToken.None);
        // Entretanto abriu-se outra leitura, ou a pessoa já mandou atualizar.
        if (found is null || !ReferenceEquals(report, _report) || _agentStop is not null) return;
        if (found.Active) _corujaActiveOn.Add(serial);
        ShowCoruja(serial, found);
        if (InstallScreen.IsVisible) InstallScreen.SetPlan(CurrentInstallPlan());
    }

    private void ShowCoruja(string serial, CorujaFound found)
    {
        _corujaFound[serial] = found;
        if (DeviceIds.Same(serial, _reportDeviceId)) AssistantScreen.SetCoruja(found);
    }

    private void ForgetCoruja(string id)
    {
        _corujaActiveOn.Remove(DeviceIds.Canonical(id) ?? id);
        _corujaFound.Remove(DeviceIds.Canonical(id) ?? id);
    }

    private async Task<CorujaUpdateOutcome> UpdateCorujaOnPhoneAsync(string serial, bool ask, CancellationToken ct)
    {
        var exec = new DeviceExec(_adbPath);
        using var artifacts = new ArtifactStore();
        var result = await CorujaUpdate.RunAsync(
            (command, ms, token) => exec.ExecuteAsync(serial, command, ms, token),
            (sha, token) => _cloud.CheckAppUpdateAsync("coruja", sha, token),
            (update, token) => artifacts.ResolveAsync(CorujaUpdate.Artifact(update), token),
            AssistantScreen.AgentStep,
            ask ? token => OnScreen(() => AssistantScreen.ConfirmAsync(L10n.T("agent.update.ask"), token)) : null, ct);
        OficinaDiag.Log.AppLog.Write($"coruja: atualização {result.Outcome}");
        if (result.Outcome is CorujaUpdateOutcome.Updated or CorujaUpdateOutcome.UpToDate
            && _corujaFound.TryGetValue(serial, out var known))
            ShowCoruja(serial, known with { Version = result.Version, HasUpdate = false });
        if (result.Outcome is CorujaUpdateOutcome.NotInstalled)
        {
            // Alguém a tirou depois da leitura: deixa de se oferecer a atualização.
            ForgetCoruja(serial);
            AssistantScreen.SetCoruja(null);
        }
        AssistantScreen.AgentSaid(result.Outcome switch
        {
            CorujaUpdateOutcome.Updated => L10n.F("agent.update.done", result.Version),
            CorujaUpdateOutcome.UpToDate => L10n.F("agent.update.none", result.Version),
            CorujaUpdateOutcome.NotInstalled => L10n.T("agent.update.missing"),
            CorujaUpdateOutcome.Unreadable => L10n.T("agent.update.unread"),
            CorujaUpdateOutcome.NoNetwork => L10n.T("coruja.err.network"),
            CorujaUpdateOutcome.ServerFailed => L10n.T("agent.update.server"),
            CorujaUpdateOutcome.DownloadFailed => L10n.T("agent.update.download"),
            CorujaUpdateOutcome.InstallFailed => L10n.T("agent.update.install"),
            CorujaUpdateOutcome.Declined => L10n.T("agent.update.declined"),
            _ => L10n.T("agent.update.unconfirmed"),
        });
        return result.Outcome;
    }

    /// <summary>
    /// Uma conversa nova com a IA sobre este telemóvel. Se não se puder falar
    /// com ela, diz-se porquê e responde o programa com o que sabe.
    /// </summary>
    private Task AskAiAsync(string text) => RunAgentAsync(needsPhone: false, async (_, ct) =>
    {
        var paidBy = _config.GetShopToken();
        var shop = paidBy;
        if (shop is null && !ChristmasOffer.Announced)
        {
            AnswerWithoutAi("agent.local.closed", text);
            return;
        }
        if (!_config.AiTalkAccepted)
        {
            if (!await AssistantScreen.ConfirmAsync(L10n.T("agent.talk.consent"), ct))
            {
                AnswerWithoutAi("agent.local.declined", text);
                return;
            }
            _config.AiTalkAccepted = true;
            _config.Save();
        }

        var serial = (_reportDeviceId ?? "").TrimEnd('!');
        var exec = new DeviceExec(_adbPath);
        var iphone = _report?.Platform == "ios";
        var samsung = string.Equals(_report?.Device.Brand, "samsung", StringComparison.OrdinalIgnoreCase);

        var install = new Firmware.SamsungInstall(AppContext.BaseDirectory,
            (command, ms, token) => exec.ExecuteAsync(serial, command, ms, token));
        var tools = new AgentToolbox((command, ms, undo, token) => exec.ExecuteAsync(serial, command, ms, token, undo))
        {
            PhoneReady = () => AndroidReady,
            ReadIphone = !iphone ? null : async (part, token) =>
                await OnScreen(() => Task.FromResult(IphoneReady)) ? await new IosCollector().ReadLiveAsync(serial, part, token) : null,
            ConfirmChanges = token => OnScreen(() => AssistantScreen.ConfirmAsync(L10n.T("agent.confirm.changes"), token)),
            // Os contactos não: mudá-los substitui a lista toda, e esta conversa não sabe quais lá estão.
            AskHome = iphone ? null : token => OnScreen(() => AskHomeAsync(token)),
            ConfirmApps = ConfirmAppsAsync,
            Removing = ShowRemoval,
            GetMaps = GetWalkMapsAsync,
            CopyingMaps = on => ShowMapProgress(on ? "agent.map.copying" : null),
            Diagnosis = DiagnosisForAgent,
            ReportProblem = AgentProblemReport("conversa"),
            WatchApps = () => _report?.WatchApps,
            AskPerson = AskPersonAsync,
            CanManageSystem = () => _profile == UserProfile.Tecnico,
            DownloadSystem = samsung ? DownloadSystemAsync : null,
            InstallSystem = samsung ? (target, token) => InstallSystemAsync(install, target, token) : null,
            InstallPending = () => install.Pending,
            PendingErase = () => install.PendingErase,
            LookForSystem = samsung
                ? (model, region, installed, token) =>
                    Firmware.SamsungSystem.LookAsync(AppContext.BaseDirectory, model, region, installed, token)
                : null,
        };
        async Task<AgentTurn> Think(System.Text.Json.Nodes.JsonArray messages, string? job, CancellationToken token)
        {
            // As ferramentas veem-se em cada volta: a pessoa pode ligar o cabo a meio.
            AgentJobRequest Request() => new("diagnose", null, ProfileName(), L10n.Current, tools.Names, shop,
                ComputerId: _config.GetOrCreateAiOfferInstallId());
            var turn = await _cloud.AgentTurnAsync(Request(), messages.DeepClone().AsArray(), job, token);
            if (turn.ErrorCode != "MODULE_NOT_ENTITLED" || !ChristmasOffer.Announced) return turn;
            // Uma loja sem o módulo não fica pior do que quem não tem conta.
            shop = null;
            return await _cloud.AgentTurnAsync(Request(), messages, job, token);
        }
        // A conversa da oferta tem metade do espaço das instalações.
        var session = new AgentSession(tools, Think, AgentSecrets(serial)) { MaxChars = 40_000, RenewsJob = true };
        ShowOnScreen(session);
        _talk = (_reportDeviceId, session, false, paidBy);
        AssistantScreen.Listening = true;

        var measured = DiagnosisForAgent();
        if (measured.Length > 16_000) measured = measured[..16_000] + "\n(cortado)";
        var ready = AssistantScreen.ReadyAnswers();
        var first = (iphone ? "É um iPhone: podes ler em direto a bateria e as falhas, e não podes mudar nada nele.\n\n" : "")
            + "Medições do programa:\n" + measured
            + (ready.Length > 0 ? "\n\nRespostas prontas que o programa já deu:\n" + ready : "")
            + "\n\nA pessoa diz: " + HidePhones(text);
        await TalkAsync(session, first, text, ct);
    });

    /// <summary>O tamanho e o sim são do programa: a IA só pede a descarga.</summary>
    private async Task<Firmware.SamsungDownloadOutcome> DownloadSystemAsync(
        string model, string region, string version, CancellationToken ct)
    {
        void Show(string? text, int? percent = null) => Dispatcher.Invoke(() => AssistantScreen.ShowProgress(text, percent));
        try
        {
            return await new Firmware.SamsungDownload(AppContext.BaseDirectory).RunAsync(model, region, version,
                (size, token) => OnScreen(() => AssistantScreen.ConfirmAsync(
                    L10n.F("agent.system.ask", version.Split('/')[0], (size / 1e9).ToString("0.0")), token)),
                percent => Show(percent is { } done ? L10n.F("agent.system.progress", done) : L10n.T("agent.system.checking"), percent), ct);
        }
        finally { Show(null); }
    }

    /// <summary>O aviso, o sim e os passos são do programa. Enquanto se escreve no telemóvel não há botão Parar.</summary>
    private async Task<Firmware.SamsungInstallOutcome> InstallSystemAsync(
        Firmware.SamsungInstall install, Firmware.SamsungTarget? target, CancellationToken ct)
    {
        var said = new HashSet<string>(StringComparer.Ordinal);
        void Say(string key) { if (said.Add(key)) AssistantScreen.AgentStep(key); }
        try
        {
            var outcome = await install.RunAsync(target,
                (wanted, token) => OnScreen(async () => wanted.Erase
                    ? await AssistantScreen.ConfirmAsync(L10n.F("agent.system.erase.ask", wanted.Build), token)
                        && await AssistantScreen.ConfirmAsync(L10n.F("agent.system.erase.sure", wanted.Model), token)
                    : await AssistantScreen.ConfirmAsync(L10n.F("agent.system.install.ask", wanted.Build), token)),
                (wanted, token) => OnScreen(() => AssistantScreen.ConfirmAsync(L10n.F("agent.system.install.same", wanted.Model), token)),
                now => Dispatcher.Invoke(() =>
                {
                    AssistantScreen.CanStop = now.Step is Firmware.SamsungInstallStep.EnteringDownloadMode or Firmware.SamsungInstallStep.Starting;
                    AssistantScreen.Waiting = now.Step == Firmware.SamsungInstallStep.Starting;
                    // O que já passou fica escrito na conversa; a linha de baixo diz onde vai agora.
                    if (now.Step == Firmware.SamsungInstallStep.Checking) Say("agent.system.step.check");
                    // As partes pequenas gravam-se em menos de um segundo: não se salta nenhuma.
                    for (var part = 1; part <= now.Part; part++) Say("agent.system.step.part" + part);
                    if (now.Step == Firmware.SamsungInstallStep.Starting) Say("agent.system.step.sent.keep");
                    if (now.NeedsPermission) Say("agent.system.step.permission");
                    // Já devia ter respondido: pode ter arrancado com a depuração USB desligada, e isso daqui não se vê.
                    else if (now is { Step: Firmware.SamsungInstallStep.Starting, Minutes: >= 3 }) Say("agent.system.step.debug");
                    AssistantScreen.ShowProgress(now.Step switch
                    {
                        Firmware.SamsungInstallStep.EnteringDownloadMode => L10n.T("agent.system.install.mode"),
                        Firmware.SamsungInstallStep.Checking => now.Percent is { } read
                            ? L10n.F("agent.system.install.checking", read) : L10n.T("agent.system.checking"),
                        Firmware.SamsungInstallStep.Installing => now.Percent is { } done
                            ? L10n.F("agent.system.install.percent", done) : L10n.F("agent.system.install.progress", now.Minutes),
                        _ when now.NeedsPermission => L10n.T("agent.system.install.permission"),
                        _ => L10n.F("agent.system.install.starting", now.Minutes, Firmware.SamsungInstall.StartMinutes),
                    }, now.Percent);
                }), ct);
            // O que acabou de acontecer diz-se logo, sem esperar pela resposta da IA.
            Dispatcher.Invoke(() =>
            {
                if (outcome == Firmware.SamsungInstallOutcome.Erased) Say("agent.system.step.sent.erase");
                else if (outcome == Firmware.SamsungInstallOutcome.Interrupted) Say("agent.system.step.broken");
                else if (outcome == Firmware.SamsungInstallOutcome.NotStarted) Say("agent.system.step.notstarted");
                else if (outcome == Firmware.SamsungInstallOutcome.NotConfirmed) Say("agent.system.step.noanswer");
            });
            OficinaDiag.Log.AppLog.Write($"sistema: instalação {outcome}");
            // Recusar, bateria fraca ou o telemóvel errado resolvem-se com a pessoa.
            if (outcome is not (Firmware.SamsungInstallOutcome.Installed or Firmware.SamsungInstallOutcome.Erased
                or Firmware.SamsungInstallOutcome.Declined
                or Firmware.SamsungInstallOutcome.NoFiles or Firmware.SamsungInstallOutcome.LowBattery
                or Firmware.SamsungInstallOutcome.OtherPhone or Firmware.SamsungInstallOutcome.WrongPhone))
                ReportProblem("install", "Instalação do sistema: " + outcome, null);
            return outcome;
        }
        catch (OperationCanceledException) when (install.Pending)
        {
            Dispatcher.Invoke(() => AssistantScreen.AgentSaid(L10n.T("agent.system.install.stopped")));
            throw;
        }
        catch (OperationCanceledException) when (AssistantScreen.Waiting)
        {
            Dispatcher.Invoke(() => AssistantScreen.AgentSaid(L10n.T("agent.system.install.unwatched")));
            throw;
        }
        finally
        {
            Dispatcher.Invoke(() =>
            {
                AssistantScreen.CanStop = true;
                AssistantScreen.Waiting = false;
                AssistantScreen.ShowProgress(null);
            });
        }
    }

    /// <summary>Uma pergunta à IA. Se ela não chegou a responder, responde o programa com o que sabe.</summary>
    private async Task TalkAsync(AgentSession session, string message, string text, CancellationToken ct)
    {
        var before = session.Rounds;
        _did.Clear();
        AgentEnd end;
        // Mesmo parada a meio ou sem rede, a pessoa fica a saber o que mudou.
        try { end = await session.RunAsync(message, ct); }
        finally { ShowWhatWasDone(); }
        ReportAgentEnd(session, end);
        if (end != AgentEnd.ServerFailed || session.Rounds > before
            || AgentErrorKey(session.LastError) == "agent.err.expired")
        {
            AfterTurn(end);
            return;
        }
        if (session.Rounds == 0) CloseTalk();
        if (session.LastError == "OFFER_ENDED") EndChristmasOffer();
        AnswerWithoutAi(session.LastError switch
        {
            "network" => "agent.local.network",
            "OFFER_DAILY_LIMIT" or "AI_QUOTA" => "agent.local.limit",
            "OFFER_CROWDED" => "agent.local.crowded",
            "OFFER_ENDED" or "MODULE_NOT_ENTITLED" or "UNAUTHORIZED" => "agent.local.closed",
            _ => "agent.local.busy",
        }, text);
    }

    private void AnswerWithoutAi(string reasonKey, string text)
    {
        AssistantScreen.AgentNotice(reasonKey);
        AssistantScreen.AnswerLocally(text);
    }

    private static string HidePhones(string text) => AgentToolbox.HidePrivate(text, "[número]", "[código]");

    /// <summary>Dúvidas e mudanças a seguir: a mesma conversa, com as mesmas ferramentas.</summary>
    private Task ContinueAgentAsync(string text) => RunAgentAsync(needsPhone: _talk is { Install: true }, async (_, ct) =>
    {
        if (_talk is not { } talk || talk.Install && !DeviceIds.Same(talk.DeviceId, _current!.Id))
        {
            AssistantScreen.AgentSaid(L10n.T("agent.connect"));
            return;
        }
        // Na instalação é o programa que troca os números por marcas, para os poder usar.
        if (talk.Install)
        {
            var end = await talk.Session.RunAsync(text, ct);
            ReportAgentEnd(talk.Session, end);
            AfterTurn(end);
        }
        else await TalkAsync(talk.Session, HidePhones(text), text, ct);
    });

    private void AfterTurn(AgentEnd end)
    {
        if (_talk is not { } talk) return;
        if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
        if (end != AgentEnd.ServerFailed) return;
        var error = AgentErrorKey(talk.Session.LastError);
        var expired = error == "agent.err.expired";
        AssistantScreen.AgentNotice(!expired ? error : talk.Install ? "agent.talk.expired" : "agent.talk.restart", canResume: !expired);
        if (expired) CloseTalk();
    }

    private void CloseTalk()
    {
        _talk = null;
        AssistantScreen.Listening = false;
    }

    private async Task RunAgentAsync(bool needsPhone, Func<DeviceReport, CancellationToken, Task> work)
    {
        if (_agentStop is not null) return;
        if (_busy)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.wait"));
            return;
        }
        if (_report is null || needsPhone && !AndroidReady)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.connect"));
            return;
        }
        using var stop = new CancellationTokenSource();
        _agentStop = stop;
        _busy = true;
        UpdateAiButtons();
        RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = InstallScreen.IsEnabled = false;
        // A mesma regra na Bancada: o telemóvel é do agente até ele acabar.
        WorkbenchAsk.IsEnabled = ManualToolsButton.IsEnabled = WorkbenchBackButton.IsEnabled = false;
        SyncToolReasons();
        AssistantScreen.BeginAgent(AndroidReady || IphoneReady);
        try
        {
            await work(_report, stop.Token);
        }
        catch (OperationCanceledException)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.stopped"));
        }
        catch (Exception ex)
        {
            OficinaDiag.Log.AppLog.Write("agente: interrompido (" + ex.GetType().Name + ")");
            AssistantScreen.AgentSaid(L10n.T("agent.error"));
            ReportException("agent", ex);
        }
        finally
        {
            AssistantScreen.EndAgent();
            RedesignNav.IsEnabled = SessionBar.IsEnabled = DeviceSelector.IsEnabled = InstallScreen.IsEnabled = true;
            WorkbenchAsk.IsEnabled = ManualToolsButton.IsEnabled = WorkbenchBackButton.IsEnabled = true;
            _agentStop = null;
            _busy = false;
            // Se o telemóvel deste trabalho não voltou, outro que esteja ligado já pode ocupar o lugar.
            SelectDevice(_current ?? NextDevice(), announce: false);
            SyncReportButtons();
            SyncToolReasons();
            LayoutAssistant();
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

        // Já lá está e ativa: quem pede para instalar quer a versão nova. O código só se gasta a instalar outra vez.
        if (precheck.OwnerAlreadyActive)
        {
            var outcome = await UpdateCorujaOnPhoneAsync(serial, ask: true, ct);
            if (outcome is CorujaUpdateOutcome.Updated or CorujaUpdateOutcome.Declined or CorujaUpdateOutcome.NoNetwork) return;
            if (!await AssistantScreen.ConfirmAsync(L10n.T("agent.reinstall.ask"), ct))
            {
                AssistantScreen.AgentSaid(L10n.T("agent.reinstall.no"));
                return;
            }
        }

        // Começa outra instalação: a conversa da anterior tem a licença já gasta.
        if (_talk is { Install: true }) CloseTalk();
        var token = _config.GetShopToken();
        if (token is null && voucher is null) voucher = await AskVoucherAsync("agent.voucher", ct);

        var model = string.IsNullOrWhiteSpace(report.Device.Model) ? target.Label : report.Device.Model;
        AssistantScreen.AgentStep("agent.step.license");
        CorujaInstallClaim claim;
        while (true)
        {
            var claimed = await _cloud.ClaimInstallAsync("coruja", RecipeDeviceKey.Compute("coruja", serial, model),
                DiagVersionText(), token, voucher, ct);
            if (claimed.Claim is { } reserved)
            {
                claim = reserved;
                break;
            }
            AssistantScreen.AgentSaid(L10n.T(CorujaClaimErrorKey(claimed.ErrorCode)));
            OficinaDiag.Log.AppLog.Write($"coruja: reserva recusada {claimed.ErrorCode}");
            // Um código recusado, ou uma loja sem instalações ou já desligada, resolve-se aqui com outro código.
            if (claimed.ErrorCode is not ("no_credits" or "UNAUTHORIZED" or "voucher_invalid" or "voucher_expired"
                or "voucher_used" or "voucher_limit" or "voucher_conflict")) return;
            voucher = await AskVoucherAsync("agent.voucher.another", ct);
        }

        var completed = false;
        try
        {
            using var artifacts = new ArtifactStore();
            if (VerifyCatalog(claim) is { } problem)
            {
                AssistantScreen.AgentSaid(L10n.T(problem));
                ReportProblem("install", "Instalação com IA: " + problem, null, "coruja");
                return;
            }
            completed = await ConverseAsync(claim, artifacts, exec, serial, precheck.Sdk ?? 28, request, ct);
        }
        finally
        {
            if (!completed)
            {
                // Outra tentativa precisa de licença nova: não pode continuar nesta conversa.
                if (_talk is { Install: true }) CloseTalk();
                // Só volta quando se leu que a Coruja não ficou administradora.
                await AbortInstallQuietlyAsync(claim);
            }
        }
        if (!completed || _talk is null) return;
        AssistantScreen.Listening = true;
        AssistantScreen.AgentSaid(L10n.T("agent.talk.open"));
    }

    private async Task<string> AskVoucherAsync(string questionKey, CancellationToken ct)
    {
        AssistantScreen.AgentSaid(L10n.T(questionKey));
        var code = (await AssistantScreen.NextMessageAsync([], ct)).Trim();
        // Uma frase não é um código: não sai do computador.
        while (!VoucherFormat.IsValidOrEmpty(code))
        {
            AssistantScreen.AgentSaid(L10n.T("agent.voucher.format"));
            code = (await AssistantScreen.NextMessageAsync([], ct)).Trim();
        }
        return code;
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
                + "\n" + LocationText(contacts, urgent)
                + "\n" + (urgent is null ? L10n.T("agent.confirm.nourgent") : L10n.F("agent.confirm.urgent", urgent.Name)), token)),
            AskHome = token => OnScreen(() => AskHomeAsync(token)),
            ConfirmApps = ConfirmAppsAsync,
            Removing = ShowRemoval,
            GetMaps = GetWalkMapsAsync,
            CopyingMaps = on => ShowMapProgress(on ? "agent.map.copying" : null),
            Diagnosis = DiagnosisForAgent,
            ReportProblem = AgentProblemReport("instalação da Coruja"),
            WatchApps = () => _report?.WatchApps,
            AskPerson = AskPersonAsync,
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
        _talk = (serial, session, true, claim.ShopToken);
        ShowOnScreen(session);
        var started = System.Diagnostics.Stopwatch.StartNew();
        OficinaDiag.Log.AppLog.Write("agente: instalação começou");

        try
        {
            var text = request;
            while (true)
            {
                var end = await session.RunAsync(text, ct);
                ReportAgentEnd(session, end);
                if (end == AgentEnd.Finished) break;
                if (end == AgentEnd.ServerFailed)
                {
                    var error = AgentErrorKey(session.LastError);
                    AssistantScreen.AgentNotice(error, canResume: error != "agent.err.expired");
                }
                if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
                text = await AssistantScreen.NextMessageAsync([], ct);
            }
        }
        catch (Exception ex) when (tools.OwnerAttempted)
        {
            // A Coruja pode já mandar no telemóvel: parar ou falhar agora não a
            // tira, e é a leitura final que decide o que acontece à licença.
            if (ex is not OperationCanceledException)
            {
                OficinaDiag.Log.AppLog.Write("agente: falhou depois de ativar (" + ex.GetType().Name + ")");
                ReportException("agent", ex);
            }
            AssistantScreen.AgentSaid(L10n.T(ex is OperationCanceledException ? "agent.stopped" : "agent.error"));
        }
        finally
        {
            tools.EndInstallation();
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
            // Sem a ativação pedida, foi a pessoa que não quis ou o telemóvel que não deixou.
            if (ownerAttempted)
                ReportProblem("install", "Instalação com IA: a Coruja não ficou ativa",
                    "A ativação foi pedida e o telemóvel não a mostra." + AgentStepsText(), "coruja");
            return false;
        }
        // O diagnóstico é de antes da instalação: o ecrã Instalar passa já a oferecer a atualização.
        _corujaActiveOn.Add(DeviceIds.Canonical(serial) ?? serial);
        InstallScreen.SetPlan(CurrentInstallPlan());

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
    private string AppsQuestion(IReadOnlyList<AgentApp> apps)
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
            && r.Key is not ("security.accounts" or "battery.serial" or "device.name" or "device.wifi" or "device.bluetooth" or "device.sim")
            && r.Value.Status != "unavailable")
        .Select(r => $"{r.Key}: {r.Value.Status}; {r.Value.Value}"));

    private static void LogStep(string name, bool ok, TimeSpan took) => OficinaDiag.Log.AppLog.Write(
        $"agente: {name} {(ok ? "feito" : "falhou")} em {took.TotalSeconds:0.0} s");

    private void ShowOnScreen(AgentSession session)
    {
        session.Said += text => AssistantScreen.AgentSaid(text);
        session.Working += call => AssistantScreen.AgentStep("agent.tool." + call.Name);
        session.Retrying += code =>
        {
            OficinaDiag.Log.AppLog.Write("agente: a IA falhou (" + code + "), nova tentativa");
            AssistantScreen.AgentStep("agent.step.retry");
        };
        // Só o nome do passo e o resultado: o que se disse na conversa não vai para o registo.
        session.Worked += LogStep;
        _agentSteps.Clear();
        session.Worked += (name, ok, _) => _agentSteps.Add($"{name}: {(ok ? "feito" : "falhou")}");
        session.Worked += (name, ok, _) => { if (ok && Did.Contains(name) && !_did.Contains(name)) _did.Add(name); };
    }

    /// <summary>As mudanças de que se dá conta no fim. A lista é do programa, e não do que a IA diz ter feito.</summary>
    private static readonly string[] Did = ["mudar_nfc", "mudar_definicao", "mudar_operacao", "parar_aplicacao",
        "libertar_temporarios", "tirar_aplicacoes", "repor_aplicacao", "instalar_sistema"];

    private readonly List<string> _did = [];

    private void ShowWhatWasDone()
    {
        if (_did.Count == 0) return;
        AssistantScreen.AgentSaid(L10n.T("agent.did.title") + "\n" + string.Join("\n", _did.Select(name => L10n.T("agent.did." + name))));
        _did.Clear();
    }

    private Task<bool> ConfirmAppsAsync(IReadOnlyList<AgentApp> apps, CancellationToken ct) => OnScreen(async () =>
    {
        var question = AppsQuestion(apps);
        if (!await AssistantScreen.ConfirmAsync(question, ct)) return false;
        // A pergunta some com o sim: a lista fica na conversa, para se saber o que saiu.
        AssistantScreen.AgentSaid(question);
        return true;
    });

    /// <summary>Quem fica a poder saber onde a pessoa está. A Coruja avisa sempre quem a Urgência chama.</summary>
    private static string LocationText(IReadOnlyList<AgentContact> contacts, AgentContact? urgent)
    {
        var names = contacts.Where(c => c.GetsLocation || c == urgent).Select(c => c.Name).ToList();
        return names.Count == 0 ? L10n.T("agent.confirm.nolocation") : L10n.F("agent.confirm.location", string.Join(", ", names));
    }

    private async Task<AgentHome?> AskHomeAsync(CancellationToken ct)
    {
        var skip = L10n.T("agent.home.skip");
        while (true)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.home.ask"));
            var address = (await AssistantScreen.NextMessageAsync([skip], ct, isPrivate: true)).Trim();
            if (address == skip) return null;
            if (!AgentHome.IsAddress(address))
            {
                AssistantScreen.AgentSaid(L10n.T("agent.home.short"));
                continue;
            }
            if (await AssistantScreen.ConfirmAsync(L10n.T("agent.home.map"), ct)) OpenMap(address);

            AssistantScreen.AgentSaid(L10n.T("agent.home.coords"));
            using var watch = WatchForMapLink();
            var pasted = await AssistantScreen.NextMessageAsync([skip], ct, isPrivate: true);
            while (pasted != skip && AgentHome.Coordinates(pasted) is null)
            {
                AssistantScreen.AgentSaid(L10n.T("agent.home.coords.bad"));
                pasted = await AssistantScreen.NextMessageAsync([skip], ct, isPrivate: true);
            }
            if (AgentHome.Coordinates(pasted) is not { } place) return null;
            if (await AssistantScreen.ConfirmAsync(L10n.F("agent.home.confirm", address), ct, isPrivate: true))
                return new(address, place.Latitude, place.Longitude);
        }
    }

    /// <summary>
    /// Enquanto se espera pelo sítio da casa, apanha o endereço do mapa assim que a pessoa o copia.
    /// Só aproveita um endereço do Google Maps copiado depois da pergunta; tudo o resto fica por usar.
    /// </summary>
    private IDisposable WatchForMapLink()
    {
        var before = ClipboardText();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            var copied = ClipboardText();
            if (copied == before || !AgentHome.IsMapLink(copied)) return;
            timer.Stop();
            Activate();
            AssistantScreen.AnswerWaiting(copied);
        };
        timer.Start();
        return new Stopper(timer.Stop);
    }

    private sealed class Stopper(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    private static string ClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        // Outro programa tem a área de transferência presa: vê-se na volta seguinte.
        catch (System.Runtime.InteropServices.COMException) { return ""; }
    }

    private void OpenMap(string address)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(address)) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AssistantScreen.AgentSaid(L10n.T("agent.home.nomap"));
        }
    }

    private void ShowRemoval((int Number, int Total, string Name)? now) => Dispatcher.Invoke(() =>
        AssistantScreen.ShowProgress(now is { } app ? L10n.F("agent.apps.removing", app.Number, app.Total, app.Name) : null,
            now is { } step ? (step.Number - 1) * 100 / step.Total : null));

    private async Task<IReadOnlyList<WalkMap>> GetWalkMapsAsync(AgentHome home, CancellationToken ct)
    {
        try
        {
            return await new WalkMapStore().GetAsync(home.Latitude, home.Longitude,
                percent => ShowMapProgress("agent.map.downloading", percent), ct);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException)
        {
            OficinaDiag.Log.AppLog.Write("agente: mapa não descarregou (" + ex.GetType().Name + ")");
            throw;
        }
        finally { ShowMapProgress(null); }
    }

    private void ShowMapProgress(string? key, int? percent = null) => Dispatcher.Invoke(() =>
        AssistantScreen.ShowProgress(key is null ? null : L10n.T(key), percent));

    private Task<string> AskPersonAsync(string text, IReadOnlyList<string> answers, CancellationToken ct) => OnScreen(() =>
    {
        AssistantScreen.AgentSaid(text);
        return AssistantScreen.NextMessageAsync(answers, ct);
    });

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
            Read("battery.serial"), Read("device.name"), Read("device.wifi"), Read("device.bluetooth")];
    }

    private static string AgentErrorKey(string? code) => code switch
    {
        "network" => "agent.err.network",
        "JOB_INVALID" or "JOB_TOO_LONG" or "CONVERSATION_TOO_LONG" => "agent.err.expired",
        _ => "agent.err.busy",
    };
}
