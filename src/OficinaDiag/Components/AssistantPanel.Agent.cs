using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>
/// A parte da conversa em que o agente trabalha: o que a pessoa disse, o que a
/// IA respondeu, os passos que está a fazer e os pedidos de confirmação. O
/// painel só mostra e devolve respostas; quem executa é a janela.
/// </summary>
public partial class AssistantPanel
{
    private enum AgentLineKind { Person, Assistant, Step, Notice }

    /// <summary>Uma linha da conversa. Os passos guardam a chave para seguirem a língua.</summary>
    /// <param name="Private">Vê-se no ecrã, mas não se copia nem se guarda.</param>
    private sealed record AgentLine(AgentLineKind Kind, string Text, bool Private = false)
    {
        public string? ResumeReportId { get; init; }
    }

    private bool _privateAnswer;

    private TaskCompletionSource<string>? _nextMessage;
    private TaskCompletionSource<bool>? _confirmation;
    private string? _confirmText;
    private bool _confirmPrivate;
    private bool _agentActive;
    private bool _agentWorking;
    private IReadOnlyList<string> _answers = [];

    private string? _progress;
    private int? _percent;
    private TextBlock? _progressText;
    private TextBlock? _progressPercent;
    private ProgressBar? _progressBar;

    // Há quanto tempo dura este passo. Sem isto, um passo demorado parece um programa parado.
    private long _stepStart;
    private TextBlock? _clock;
    private DispatcherTimer? _clockTimer;

    private bool _onPhone;
    private bool _canStop = true;

    /// <summary>Falso enquanto parar estragava o telemóvel: o botão desaparece em vez de prometer o que não faz.</summary>
    public bool CanStop
    {
        get => _canStop;
        set { if (_canStop != value) { _canStop = value; Render(); } }
    }

    private bool _waiting;

    /// <summary>Só se espera pelo telemóvel: o botão diz isso, para se ver que parar aqui não estraga nada.</summary>
    public bool Waiting
    {
        get => _waiting;
        set { if (_waiting != value) { _waiting = value; Render(); ScrollToEnd(); } }
    }

    /// <summary>A pessoa escreveu. A janela decide se instala, atualiza ou conversa.</summary>
    public event EventHandler<string>? Asked;
    public event EventHandler? StopRequested;

    /// <summary>Há uma conversa aberta: uma leitura nova do mesmo telemóvel não a apaga.</summary>
    public bool Listening
    {
        get => _listening;
        set
        {
            _listening = value;
            if (!value) ForgetResume();
            Render();
        }
    }

    private bool _listening;

    /// <summary>Há um agente a trabalhar: o painel tem de ficar sempre à mão.</summary>
    public bool AgentActive => _agentActive;

    /// <param name="onPhone">Falso numa conversa sem telemóvel ligado: aí não se pede para manter o cabo.</param>
    public void BeginAgent(bool onPhone = true)
    {
        _onPhone = onPhone;
        (_progress, _percent) = (null, null);
        _agentActive = true;
        SetAgentWorking(true);
    }

    public void EndAgent()
    {
        _agentActive = _agentWorking = false;
        _answers = [];
        _progress = null;
        _percent = null;
        _canStop = true;
        _waiting = false;
        _nextMessage?.TrySetCanceled();
        _confirmation?.TrySetCanceled();
        _choice?.TrySetCanceled();
        _nextMessage = null;
        _confirmation = null;
        _choice = null;
        Render();
        ScrollToEnd();
    }

    /// <summary>Já se falou deste telemóvel aqui.</summary>
    public bool HasTalk => _turns.Count > 0;

    /// <summary>O mesmo que escrever na caixa deste painel e enviar.</summary>
    public void Say(string text) => TakeMessage(text);

    public void PersonSaid(string text) => AddLine(new(AgentLineKind.Person, text));

    public void AgentSaid(string text, bool isPrivate = false) => AddLine(new(AgentLineKind.Assistant, text, isPrivate));

    public void AgentNotice(string key, bool canResume = false) =>
        AddLine(new(AgentLineKind.Notice, key) { ResumeReportId = canResume ? _reportId : null });

    private void ForgetResume()
    {
        if (_turns.LastOrDefault()?.Line is { ResumeReportId: not null } line)
            _turns[^1] = _turns[^1] with { Line = line with { ResumeReportId = null } };
    }

    public void AgentStep(string labelKey)
    {
        _stepStart = Environment.TickCount64;
        AddLine(new(AgentLineKind.Step, labelKey));
    }

    private TextBlock Clock()
    {
        _clock = Text("", 14, "BodyDimBrush", margin: new Thickness(0, 0, 14, 0));
        _clock.VerticalAlignment = VerticalAlignment.Center;
        if (_clockTimer is null)
        {
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => TickClock();
        }
        if (IsLoaded) _clockTimer.Start();
        TickClock();
        return _clock;
    }

    private void TickClock()
    {
        var seconds = (Environment.TickCount64 - _stepStart) / 1000;
        // Um passo rápido não precisa de relógio.
        if (_clock is not null) _clock.Text = seconds < 5 ? "" : $"{seconds / 60}:{seconds % 60:00}";
    }

    public void SetAgentWorking(bool working)
    {
        _agentWorking = working;
        if (!working)
            (_progress, _percent) = (null, null);
        _stepStart = Environment.TickCount64;
        Render();
        ScrollToEnd();
    }

    /// <summary>Quanto falta num passo demorado, ou null no fim. Só muda esta linha: refazer a conversa apagava o texto selecionado.</summary>
    /// <param name="percent">Medida, ou null para uma barra sem fim à vista.</param>
    public void ShowProgress(string? text, int? percent = null)
    {
        (_progress, _percent) = (text, text is null ? null : percent);
        if (text is not null && _progressText is { } line && _progressBar is { } bar)
        {
            line.Text = text;
            if (_progressPercent is { } label)
            {
                label.Text = percent is { } value ? $"{value}%" : "";
                label.Visibility = ShowPercent(text, percent) ? Visibility.Visible : Visibility.Collapsed;
            }
            bar.IsIndeterminate = percent is null;
            bar.Value = percent ?? 0;
            AutomationProperties.SetName(bar, text);
        }
        else
        {
            Render();
            ScrollToEnd();
        }
    }

    /// <summary>Espera pelo que a pessoa escrever, ou por um dos botões de <paramref name="answers"/>.</summary>
    /// <param name="isPrivate">O que se escrever fica só no ecrã, fora da conversa que se copia.</param>
    public async Task<string> NextMessageAsync(IReadOnlyList<string> answers, CancellationToken ct, bool isPrivate = false)
    {
        _privateAnswer = isPrivate;
        var wait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _nextMessage = wait;
        _answers = answers;
        SetAgentWorking(false);
        FocusQuestion();
        try
        {
            using (ct.Register(() => wait.TrySetCanceled(ct)))
                return await wait.Task;
        }
        finally
        {
            if (ReferenceEquals(_nextMessage, wait)) _nextMessage = null;
            _privateAnswer = false;
            _answers = [];
            if (_agentActive) SetAgentWorking(true);
        }
    }

    /// <summary>Confirmação do que não tem volta. O texto é do programa, nunca da IA.</summary>
    public async Task<bool> ConfirmAsync(string text, CancellationToken ct, bool isPrivate = false)
    {
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _confirmation = wait;
        _confirmText = text;
        _confirmPrivate = isPrivate;
        SetAgentWorking(false);
        try
        {
            using (ct.Register(() => wait.TrySetCanceled(ct)))
            {
                var yes = await wait.Task;
                // O aviso e a resposta ficam na conversa: sem eles, quem a copiasse não via o que foi autorizado.
                _confirmation = null;
                AgentSaid(text, isPrivate);
                PersonSaid(L10n.T(yes ? "agent.confirm.yes" : "agent.confirm.no"));
                return yes;
            }
        }
        finally
        {
            _confirmation = null;
            _confirmText = null;
            if (_agentActive) SetAgentWorking(true);
        }
    }

    private TaskCompletionSource<int>? _choice;
    private string _choiceText = "";
    private IReadOnlyList<string> _options = [];

    /// <summary>
    /// Uma escolha da pessoa, feita só por botões. O texto é do programa e nenhuma opção se
    /// destaca: aqui não há resposta certa. Devolve a posição da opção escolhida.
    /// </summary>
    public async Task<int> ChooseAsync(string text, IReadOnlyList<string> options, CancellationToken ct)
    {
        var wait = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        (_choice, _choiceText, _options) = (wait, text, options);
        SetAgentWorking(false);
        try
        {
            using (ct.Register(() => wait.TrySetCanceled(ct)))
                return await wait.Task;
        }
        finally
        {
            if (ReferenceEquals(_choice, wait)) _choice = null;
            if (_agentActive) SetAgentWorking(true);
        }
    }

    // Onde começa a conversa privada: o que está para trás volta a aparecer quando ela acaba.
    private int? _privateFrom;

    public bool IsPrivate => _privateFrom is not null;

    /// <summary>Daqui até <see cref="EndPrivate"/>, a conversa não se copia nem se guarda, e no fim apaga-se.</summary>
    public void BeginPrivate()
    {
        _privateFrom = _turns.Count;
        Render();
    }

    public void EndPrivate()
    {
        if (_privateFrom is not { } from) return;
        _turns.RemoveRange(from, _turns.Count - from);
        _privateFrom = null;
        QuestionBox.Clear();
        Render();
    }

    /// <summary>Sem a IA: a resposta pronta do programa, por baixo do que a pessoa já escreveu.</summary>
    public void AnswerLocally(string text)
    {
        var topics = AssistantGuide.MatchAll(text);
        Add([new Turn("", topics.Count > 0 ? topics[0] : null), .. topics.Skip(1).Select(t => new Turn(null, t))]);
    }

    /// <summary>Responde pela pessoa à pergunta em espera, com o que o programa encontrou sozinho.</summary>
    public void AnswerWaiting(string text) => _nextMessage?.TrySetResult(text);

    private void TakeMessage(string text)
    {
        if (_nextMessage is { } waiting)
        {
            AddLine(new(AgentLineKind.Person, HideCode(text), _privateAnswer && !_answers.Contains(text)));
            waiting.TrySetResult(text);
            return;
        }
        // Com o agente a trabalhar, a caixa está fechada; nada se perde aqui.
        if (_agentActive) return;
        AddLine(new(AgentLineKind.Person, HideCode(text)));
        Asked?.Invoke(this, text);
    }

    /// <summary>O código da família traz uma chave: não fica escrito no ecrã.</summary>
    private static string HideCode(string text) =>
        Agent.AgentToolbox.FamilyCode.Replace(text, _ => L10n.T("agent.familycode"));

    private void AddLine(AgentLine line)
    {
        _turns.Add(new Turn(null, null, line));
        Render();
        ScrollToEnd();
    }

    private void ScrollToEnd() => Dispatcher.InvokeAsync(() =>
    {
        // Avisos longos (por exemplo, apagar o Samsung) leem-se desde o título.
        if ((_confirmation is not null || _choice is not null) && Conversation.Children.Count > 0
            && Conversation.Children[^1] is FrameworkElement card
            && card.ActualHeight > ConversationScroll.ViewportHeight - 16)
        {
            var top = card.TranslatePoint(new Point(), ConversationColumn).Y;
            ConversationScroll.ScrollToVerticalOffset(Math.Max(0, ConversationColumn.Margin.Top + top - 8));
        }
        // A oferta vem depois da conversa. A última resposta tem de ficar à vista.
        else if (!_agentActive && Conversation.Children.Count > 0)
            ConversationScroll.ScrollToVerticalOffset(Math.Max(0, ConversationColumn.Margin.Top
                + Conversation.ActualHeight + 10 - ConversationScroll.ViewportHeight));
        else ConversationScroll.ScrollToEnd();
    }, DispatcherPriority.Loaded);

    private bool CanResume(AgentLine line) =>
        line.ResumeReportId is not null && line.ResumeReportId == _reportId && _report is not null
        && !IsPrivate && (_agentActive ? _nextMessage is not null : _listening)
        && ReferenceEquals(_turns.LastOrDefault()?.Line, line);

    private Border Notice(AgentLine line)
    {
        var body = new StackPanel();
        body.Children.Add(Readable(L10n.T(line.Text), TalkSize, "FgBrush"));
        if (CanResume(line))
        {
            var resume = AgentButton("assistant.resume", true, () =>
            {
                // É uma mensagem normal. Nunca repetir a operação nem confirmar pela pessoa.
                if (CanResume(line)) TakeMessage(L10n.T("assistant.resume.message"));
            });
            resume.HorizontalAlignment = HorizontalAlignment.Left;
            resume.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(resume);
        }
        var card = new Border
        {
            Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10), Child = body,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
        return card;
    }

    private FrameworkElement AgentElement(AgentLine line) => line.Kind switch
    {
        AgentLineKind.Person => Question(line.Text, TalkSize, line.Private),
        AgentLineKind.Notice => Notice(line),
        AgentLineKind.Assistant => Readable(line.Text, TalkSize, "FgBrush", new Thickness(0, 14, 0, 0), line.Private),
        _ => Text(L10n.T(line.Text), _wide ? 15 : 13, "BodyDimBrush", margin: new Thickness(0, 6, 0, 0)),
    };

    private void RenderAgentState()
    {
        AiOffer.Visibility = _agentActive || _wide ? Visibility.Collapsed : Visibility.Visible;
        UpdateComposer();
        _progressText = null;
        _progressPercent = null;
        _progressBar = null;
        _clock = null;
        _clockTimer?.Stop();
        if (!_agentActive) return;

        if (_confirmation is not null)
        {
            Conversation.Children.Add(ConfirmCard());
            return;
        }
        if (_choice is not null)
        {
            Conversation.Children.Add(ChoiceCard());
            return;
        }
        StackPanel? progressBody = null;
        if (_agentWorking && _progress is { } progress)
        {
            var body = new StackPanel();
            progressBody = body;
            var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _progressPercent = Text(_percent is { } value ? $"{value}%" : "", TalkSize, "FgBrush", FontWeights.SemiBold);
            _progressPercent.Visibility = ShowPercent(progress, _percent) ? Visibility.Visible : Visibility.Collapsed;
            _progressPercent.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(_progressPercent, Dock.Right);
            heading.Children.Add(_progressPercent);
            _progressText = Text(progress, TalkSize, "FgBrush", FontWeights.SemiBold);
            heading.Children.Add(_progressText);
            body.Children.Add(heading);
            _progressBar = new ProgressBar { Maximum = 100, Height = 6, IsIndeterminate = _percent is null, Value = _percent ?? 0 };
            _progressBar.SetResourceReference(ProgressBar.ForegroundProperty, "AccentBrush");
            AutomationProperties.SetName(_progressBar, progress);
            body.Children.Add(_progressBar);
            var panel = new Border
            {
                Margin = new Thickness(0, 16, 0, 0),
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(10),
                Child = body
            };
            panel.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
            Conversation.Children.Add(panel);
        }
        var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (_agentWorking && _progress is null)
        {
            var working = Text(L10n.T(_onPhone ? "agent.working" : "agent.thinking"), 14, "BodyDimBrush", margin: new Thickness(0, 0, 14, 0));
            working.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(working);
        }
        if (_agentWorking) row.Children.Add(Clock());
        else foreach (var answer in _answers)
            // Entre várias respostas nenhuma se destaca: o programa não sugere a escolha.
            row.Children.Add(TextButton(answer, primary: _answers.Count == 1, () => TakeMessage(answer)));
        if (_canStop) row.Children.Add(StopButton());
        if (progressBody is not null) progressBody.Children.Add(row);
        else Conversation.Children.Add(row);
    }

    private static bool ShowPercent(string text, int? percent) => percent is not null && !text.Contains('%');

    private Button StopButton() =>
        AgentButton(_privateFrom is not null ? "watch.service.hide" : _waiting ? "agent.stop.waiting" : "agent.stop", primary: false, () => StopRequested?.Invoke(this, EventArgs.Empty));

    private Border ChoiceCard()
    {
        var body = new StackPanel();
        body.Children.Add(Readable(_choiceText, TalkSize, "FgBrush", new Thickness(0, 0, 0, 12)));
        for (var i = 0; i < _options.Count; i++)
        {
            var index = i;
            var option = TextButton(_options[i], primary: false, () => _choice?.TrySetResult(index));
            option.Content = new TextBlock { Text = _options[i], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            option.Margin = new Thickness(0, 0, 0, 8);
            option.HorizontalAlignment = HorizontalAlignment.Stretch;
            body.Children.Add(option);
        }
        var hide = StopButton();
        hide.HorizontalAlignment = HorizontalAlignment.Left;
        hide.Margin = new Thickness(0, 8, 0, 6);
        body.Children.Add(hide);
        return Card(body);
    }

    private Border ConfirmCard()
    {
        var body = new StackPanel();
        body.Children.Add(Text(L10n.T("agent.confirm.title"), TalkSize + 1, "FgBrush", FontWeights.SemiBold));
        body.Children.Add(Readable(_confirmText ?? "", TalkSize, "BodyDimBrush", new Thickness(0, 4, 0, 12), _confirmPrivate));
        var buttons = new WrapPanel();
        buttons.Children.Add(AgentButton("agent.confirm.yes", primary: true, () => _confirmation?.TrySetResult(true)));
        buttons.Children.Add(AgentButton("agent.confirm.no", primary: false, () => _confirmation?.TrySetResult(false)));
        // «Não» recusa só este passo; para desistir de tudo é preciso Parar.
        buttons.Children.Add(StopButton());
        body.Children.Add(buttons);
        return Card(body);
    }

    private static Border Card(UIElement body)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(14, 12, 14, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        card.SetResourceReference(Border.BorderBrushProperty, "AccentTextBrush");
        return card;
    }

    private static Button AgentButton(string key, bool primary, Action click) => TextButton(L10n.T(key), primary, click);

    private static Button TextButton(string text, bool primary, Action click)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        if (primary) button.Tag = "ativo";
        button.SetResourceReference(StyleProperty, primary ? "TermStageButton" : "TermButton");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }
}
