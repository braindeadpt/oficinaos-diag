using System.Windows;
using OficinaDiag.Agent;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Profiles;
using OficinaDiag.Views;

namespace OficinaDiag;

/// <summary>O que falha no programa conta-se à equipa, se a pessoa disse que sim.</summary>
public partial class MainWindow : Window
{
    private ProblemReporter _problems = null!;
    private bool _reportsAskOpen;
    private readonly List<string> _agentSteps = [];

    /// <summary>Para os erros que chegam ao App fora desta janela, e às vezes fora da sua thread.</summary>
    internal static Action<Exception>? CrashReported { get; private set; }

    private void InitializeProblemReports()
    {
        _problems = new ProblemReporter(ProblemReporter.DefaultFolder,
            (report, ct) => _cloud.SendProblemAsync(report, _config.GetOrCreateAiOfferInstallId(), ct),
            () => _config.ReportProblems == true);
        CrashReported = ex => ReportException("crash", ex);
    }

    /// <summary>Pergunta uma vez só. Fechar o programa sem responder não conta como resposta.</summary>
    private async Task AskAboutReportsAsync()
    {
        if (_config.ReportProblems is not null || EntradaEmCurso || _scanConsentPanel is not null) return;
        _reportsAskOpen = true;
        try
        {
            var accepted = await OpenConsent("reports.ask");
            if (PresentationSource.FromVisual(this) is null) return;
            _config.ReportProblems = accepted;
            _config.Save();
        }
        finally { _reportsAskOpen = false; }
        // O telemóvel ligado durante a pergunta ficou à espera.
        if (_current is not null) MaybeQueueAutoScan(_current);
    }

    private void ReportProblem(string kind, string code, string? detail, string program = "diag")
    {
        if (SaveReport(kind, code, detail, program)) SendPendingReports();
    }

    private bool SaveReport(string kind, string code, string? detail, string program) => _problems.Save(
        new ProblemReport(kind, program, code, string.IsNullOrWhiteSpace(detail) ? code : detail, PhoneModel(), DiagVersionText()),
        [_current?.Id?.TrimEnd('!'), _reportDeviceId?.TrimEnd('!'), .. AgentSecrets("")]);

    private void SendPendingReports() => _ = Task.Run(() => _problems.FlushAsync());

    private void ReportException(string kind, Exception ex)
    {
        // Corre dentro de quem trata os erros: rebentar aqui fechava o programa.
        try
        {
            if (!ProblemReporter.IsProgramFault(ex)) return;
            var cause = ex.GetBaseException();
            ReportProblem(kind, ProblemReporter.CodeOf(ex), $"{cause.GetType().Name}: {cause.Message}\n{cause.StackTrace}");
        }
        catch (Exception failure)
        {
            OficinaDiag.Log.AppLog.Write("relatos: não consegui contar um erro (" + failure.GetType().Name + ")");
        }
    }

    /// <summary>Marca, modelo e versão. Nunca o nome que o dono deu ao telemóvel.</summary>
    private string? PhoneModel()
    {
        if (_report is { } report && DeviceNames.Full(report.Device) is { Length: > 0 } model)
            return $"{model}, {(report.Platform == "ios" ? "iOS" : "Android")} {report.Device.OsVersion}".Trim();
        return _current?.Kind == DeviceKind.Android ? _current.Label : null;
    }

    private void ReportAgent(string code, string detail) => ReportProblem("agent", code, detail + AgentStepsText());

    /// <summary>Só os nomes dos passos e se resultaram. O que se disse na conversa fica no computador.</summary>
    private string AgentStepsText() => _agentSteps.Count == 0 ? "" : "\n\nPassos:\n" + string.Join('\n', _agentSteps.TakeLast(40));

    private void ReportAgentEnd(AgentSession session, AgentEnd end)
    {
        // Sem o código, uma falha do servidor não se distingue das outras.
        if (end == AgentEnd.ServerFailed) OficinaDiag.Log.AppLog.Write($"agente: a IA não respondeu ({session.LastError}), ao fim de {session.Rounds} respostas");
        if (end == AgentEnd.TooLong) ReportAgent("Assistente IA: demasiadas voltas sem acabar", $"{session.Rounds} respostas da IA");
        // Sem rede, limites e licenças não são defeitos.
        if (end == AgentEnd.ServerFailed && session.LastError is not ("network" or "AI_BUSY" or "AI_QUOTA" or "JOB_INVALID"
            or "UNAUTHORIZED" or "MODULE_NOT_ENTITLED" or "OFFER_ENDED" or "OFFER_DAILY_LIMIT" or "OFFER_CROWDED"))
            ReportAgent("Assistente IA: o servidor respondeu " + session.LastError, $"{session.Rounds} respostas da IA antes da falha");
    }

    /// <summary>A IA também conta o que falhou. Null sem o sim da pessoa: a ferramenta nem lhe é oferecida.</summary>
    private Action<string, string>? AgentProblemReport(string work) => _config.ReportProblems != true ? null
        : (failed, text) => Dispatcher.Invoke(() =>
            ReportAgent($"Assistente IA, {work}: {(failed.Length == 0 ? "sugestão" : failed)}", HidePhones(text)));

    private void OpenFeedback() => new FeedbackDialog(async text =>
    {
        if (!SaveReport(ProblemReporter.Feedback, "Comunicado por uma pessoa", $"{text}\n\nPerfil: {ProfileStore.ToStorage(_profile)}", "diag"))
            return FeedbackResult.Failed;
        return await Task.Run(() => _problems.FlushAsync()) switch
        {
            OutboxDeliveryStatus.Sent => FeedbackResult.Sent,
            OutboxDeliveryStatus.RetryLater => FeedbackResult.Waiting,
            _ => FeedbackResult.Failed,
        };
    }) { Owner = this }.ShowDialog();
}
