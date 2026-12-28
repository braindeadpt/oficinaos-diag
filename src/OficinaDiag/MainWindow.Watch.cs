using System.IO;
using Microsoft.Win32;
using OficinaDiag.Agent;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Presentation;
using OficinaDiag.Reports;

namespace OficinaDiag;

/// <summary>
/// O serviço de espionagem, com a pessoa ao lado. A conversa é privada: não se copia, não se
/// guarda e apaga-se do ecrã no fim. Se chegar alguém, fecha-se sem dizer porquê.
/// </summary>
public partial class MainWindow
{
    // Depois de fechar à pressa, este relatório deixa de chamar a atenção no resumo.
    private DeviceReport? _watchQuiet;

    private void ShowWatchResult() => StateScreen.SetWatch(WatchPresenter.Build(_report!),
        service: WatchService.Available && _report!.WatchApps is not null, quiet: ReferenceEquals(_watchQuiet, _report));

    private Task RunWatchServiceAsync() => RunAgentAsync(needsPhone: true, async (report, ct) =>
    {
        OpenAssistant();
        if (_config.GetShopToken() is not { } shop)
        {
            AssistantScreen.AgentSaid(L10n.T("watch.service.shop"));
            return;
        }
        AssistantScreen.BeginPrivate();
        var closedCalmly = false;
        try
        {
            closedCalmly = await ConductWatchAsync(shop, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Não segue para os relatos de falhas: diria que este serviço esteve a correr.
            OficinaDiag.Log.AppLog.Write("agente: interrompido (" + ex.GetType().Name + ")");
        }
        finally
        {
            AssistantScreen.EndPrivate();
            if (!closedCalmly)
            {
                _watchQuiet = report;
                StateScreen.ShowArea(null);
                ShowWatchResult();
                AssistantScreen.AgentSaid(L10n.T("watch.service.later"));
            }
        }
    });

    /// <returns>Verdade quando foi a pessoa que deu a conversa por terminada.</returns>
    private async Task<bool> ConductWatchAsync(string shop, CancellationToken ct)
    {
        string[] Labels(params string[] keys) => keys.Select(k => L10n.T(k)).ToArray();

        if (await AssistantScreen.ChooseAsync(L10n.T("watch.service.alone"),
                Labels("watch.service.alone.yes", "watch.service.alone.no"), ct) != 0) return false;
        if (await AssistantScreen.ChooseAsync(L10n.T("watch.service.consent"),
                Labels("watch.service.consent.yes", "watch.service.consent.no"), ct) != 0) return true;

        var serial = (_reportDeviceId ?? "").TrimEnd('!');
        var exec = new DeviceExec(_adbPath, new PrivateAuditSink(AuditLog.Default));
        AgentToolbox tools = null!;
        tools = new AgentToolbox((command, ms, undo, token) => exec.ExecuteAsync(serial, command, ms, token, undo))
        {
            PhoneReady = () => AndroidReady,
            Diagnosis = DiagnosisForAgent,
            WatchApps = () => _report?.WatchApps,
            WatchReport = () => _report,
            AskPerson = (text, answers, token) =>
                AskPersonAsync(tools.ShowNames(text), answers.Select(tools.ShowNames).ToList(), token),
            AskDecision = token => OnScreen(() => AskWatchDecisionAsync(token)),
            ConfirmClean = (app, token) => OnScreen(async () => await AssistantScreen.ChooseAsync(
                L10n.F(app.Erases ? "watch.service.clean.erase" : "watch.service.clean.off", app.Name),
                Labels("watch.service.clean.yes", "watch.service.clean.no"), token) == 0),
            CheckAgain = token => OnScreen(async () =>
            {
                var read = await Task.Run(() => new AndroidCollector(_adbPath).CheckWatchAgainAsync(_report!, serial, token), token);
                if (read) ShowWatchResult();
                return read;
            }),
            SaveReport = (draft, token) => OnScreen(() => SaveWatchReportAsync(draft, token)),
        };
        var session = new AgentSession(tools, (messages, job, token) => _cloud.AgentTurnAsync(
            new AgentJobRequest("watch", null, ProfileName(), L10n.Current, tools.Names, shop), messages, job, token),
            AgentSecrets(serial)) { RenewsJob = true };
        session.Said += text => AssistantScreen.AgentSaid(tools.ShowNames(text));
        session.Working += call => AssistantScreen.AgentStep("agent.tool." + call.Name);

        var close = L10n.T("watch.service.close");
        var message = "A pessoa dona do telemóvel está presente e a sós, e aceitou que esta conversa use IA. Podes começar.";
        while (true)
        {
            var end = await session.RunAsync(message, ct);
            if (end == AgentEnd.Hushed) return false;
            if (end == AgentEnd.TooLong) AssistantScreen.AgentSaid(L10n.T("agent.toolong"));
            if (end == AgentEnd.ServerFailed)
                AssistantScreen.AgentSaid(L10n.T(session.LastError is "MODULE_NOT_ENTITLED" or "UNAUTHORIZED" or "INVALID_BODY"
                    ? "watch.service.closed" : AgentErrorKey(session.LastError)));
            var said = await AssistantScreen.NextMessageAsync(end == AgentEnd.WaitingForPerson ? [] : [close], ct);
            if (said == close) return true;
            message = HidePhones(said);
        }
    }

    /// <summary>
    /// Quem está ao computador lê a explicação da IA antes de guardar. O ficheiro não se abre sozinho nem
    /// fica nos recentes do Windows: ficava à vista de quem usasse este computador a seguir.
    /// </summary>
    private async Task<WatchReportEnd> SaveWatchReportAsync(WatchReportDraft draft, CancellationToken ct)
    {
        var chosen = await AssistantScreen.ChooseAsync(L10n.F("watch.report.ask", draft.Explanation),
            [L10n.T("watch.report.save"), L10n.T("watch.report.facts"), L10n.T("watch.report.no")], ct);
        if (chosen > 1) return WatchReportEnd.NotWanted;
        var dialog = new SaveFileDialog
        {
            Filter = L10n.T("watch.report.filter"),
            FileName = $"{L10n.T("watch.report.file")}-{DateTime.Now:yyyyMMdd-HHmm}.html",
            AddToRecent = false,
        };
        if (dialog.ShowDialog(this) != true) return WatchReportEnd.NotWanted;
        ct.ThrowIfCancellationRequested();
        try
        {
            File.WriteAllText(dialog.FileName, chosen == 0 ? draft.Html : draft.FactsHtml);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return WatchReportEnd.Failed;
        }
        AssistantScreen.AgentSaid(L10n.F("watch.report.saved", Path.GetFileName(dialog.FileName)));
        return WatchReportEnd.Saved;
    }

    private async Task<WatchDecision> AskWatchDecisionAsync(CancellationToken ct)
    {
        string[] options = [L10n.T("watch.service.decide.leave"), L10n.T("watch.service.decide.help"), L10n.T("watch.service.decide.clean")];
        var chosen = await AssistantScreen.ChooseAsync(L10n.T("watch.service.decide"), options, ct);
        AssistantScreen.PersonSaid(options[chosen]);
        // Os contactos são do programa: a IA não os diz de cabeça.
        if (chosen == 1) AssistantScreen.AgentSaid(L10n.T("watch.help.contacts"));
        return chosen switch { 0 => WatchDecision.Leave, 1 => WatchDecision.GetHelp, _ => WatchDecision.Clean };
    }
}
