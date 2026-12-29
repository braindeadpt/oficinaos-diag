using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>
/// Assistente IA. Recebe a queixa, mostra as medições que a explicam e propõe
/// uma solução. O que se escreve vai para a IA; os exemplos e a falta de
/// Internet têm respostas prontas, feitas aqui com o relatório aberto.
/// O painel nunca executa nada: pede à janela, que passa pelos ecrãs de sempre.
/// </summary>
public partial class AssistantPanel : UserControl
{
    /// <summary>
    /// Uma pergunta feita: guarda-se o tema e não a resposta, para ela seguir a língua e o relatório.
    /// <c>Written</c> vazio quer dizer que o que a pessoa escreveu já está na linha de cima.
    /// </summary>
    private sealed record Turn(string? Written, AssistantTopic? Topic, AgentLine? Line = null);

    private readonly List<Turn> _turns = [];
    private DeviceReport? _report;
    private DeviceStatePresentation? _state;
    private string? _reportId;
    private Install.CorujaFound? _coruja;
    private bool _canApply;
    private bool _canTest;
    private bool _personal;

    public AssistantPanel()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= Render;
            L10n.Changed += Render;
            Render();
        };
        Unloaded += (_, _) =>
        {
            L10n.Changed -= Render;
            _clockTimer?.Stop();
        };
        SizeChanged += (_, e) => { if (_wide && e.WidthChanged) ShowPhoneSummary(); };
        IsVisibleChanged += (_, _) =>
        {
            if (Motion.Allowed(this) && ShowClose)
                Motion.Play(Frame, OpacityProperty, 0.6, 1, 150);
        };
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? AiRequested;
    public event EventHandler? CorujaUpdateRequested;
    public event EventHandler<DeviceArea>? AreaRequested;
    public event EventHandler<AssistantAction>? ActionRequested;

    /// <summary>Aberto por cima do conteúdo precisa de se poder fechar; fixo ao lado, não.</summary>
    public bool ShowClose
    {
        get => CloseButton.Visibility == Visibility.Visible;
        set => CloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _wide;

    private double TalkSize => _wide ? 16 : 14;

    /// <summary>A conversa ocupa a página toda, numa coluna de leitura ao centro, com o telemóvel ao lado.</summary>
    public bool Wide
    {
        get => _wide;
        set
        {
            if (_wide == value) return;
            _wide = value;
            Frame.BorderThickness = new Thickness(value ? 0 : 1, 0, 0, 0);
            TitleBar.Padding = new Thickness(18, 12, value ? 18 : 12, 12);
            TitleBar.BorderThickness = new Thickness(0, 0, 0, value ? 0 : 1);
            foreach (var column in new FrameworkElement[] { TitleRow, ConversationColumn, QuestionRow })
                column.MaxWidth = value ? 760 : double.PositiveInfinity;
            QuestionBox.FontSize = PlaceholderText.FontSize = value ? 16 : 14;
            QuestionBox.MinHeight = value ? 52 : 40;
            SendButton.MinHeight = QuestionBox.MinHeight;
            QuestionBox.Padding = value ? new Thickness(13, 13, 13, 13) : new Thickness(9, 8, 9, 8);
            PlaceholderText.Margin = value ? new Thickness(17, 15, 8, 0) : new Thickness(13, 10, 8, 0);
            Render();
        }
    }

    private void ShowPhoneSummary()
    {
        PhoneSummary.Visibility = _wide && _report is not null && _state is not null && !IsPrivate && ActualWidth >= 1040
            ? Visibility.Visible : Visibility.Collapsed;
        PhoneSummaryRows.Children.Clear();
        if (PhoneSummary.Visibility != Visibility.Visible || _state is null || _report is null) return;
        SummaryName.Text = _state.DeviceName;
        SummaryCaption.Text = L10n.T("assistant.phone.reading");
        SummaryMap.DeviceFamily = _report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : "holepunch";
        SummaryMap.ShowProgress(_state.Tested, _state.Total);
        SummaryMap.Markers = _state.Markers.Select(m => new PhoneMapMarker(m.Zone, m.Number, m.Label, m.X, m.Y)).ToList();
        foreach (var area in DeviceAreasPresenter.Build(_report, _state).Where(a => a.Area
            is DeviceArea.Battery or DeviceArea.Thermal or DeviceArea.Storage or DeviceArea.Crashes))
        {
            var divider = new Border { Height = 1, Margin = new Thickness(0, 9, 0, 9) };
            divider.SetResourceReference(Border.BackgroundProperty, "LineBrush");
            PhoneSummaryRows.Children.Add(divider);
            PhoneSummaryRows.Children.Add(Text(area.Title, 14, "FgBrush", FontWeights.SemiBold));
            PhoneSummaryRows.Children.Add(Text(DeviceValueText.Sentence(area.Summary), 14, "BodyDimBrush", margin: new Thickness(0, 2, 0, 0)));
        }
    }

    public void SetContext(DeviceReport? report, DeviceStatePresentation? state, bool canApply, bool canTest, bool personal)
    {
        if (state?.ReportId != _reportId) ForgetResume();
        // Outro telemóvel é outra conversa: uma resposta antiga ficava a falar
        // das medições do aparelho anterior.
        if (state?.ReportId != _reportId && !_agentActive && !_listening)
        {
            _turns.Clear();
            QuestionBox.Clear();
            ConversationScroll.ScrollToTop();
        }
        _reportId = state?.ReportId;
        _report = report;
        _state = state;
        _canApply = canApply;
        _canTest = canTest;
        _personal = personal;
        Render();
    }

    /// <summary>A Coruja que está neste telemóvel, ou null se não houver nada a dizer.</summary>
    public void SetCoruja(Install.CorujaFound? found)
    {
        if (_coruja == found) return;
        _coruja = found;
        Render();
    }

    public void SetAiEnabled(bool enabled) => AiOffer.IsEnabled = enabled;

    /// <summary>Volta a escrever os textos sem mudar a conversa.</summary>
    public void RefreshTexts() => Render();

    public void FocusQuestion() => QuestionBox.Focus();

    public void Ask(AssistantTopic topic) => Add(new Turn(null, topic));

    private void Add(params Turn[] turns)
    {
        if (_report is null) return;
        _turns.AddRange(turns);
        Render();
        // A pergunta fica no topo e a resposta lê-se para baixo; ir para o fim
        // escondia o princípio de uma resposta longa.
        Dispatcher.InvokeAsync(() =>
        {
            var first = Conversation.Children.Count - turns.Sum(t => t.Written == "" ? 1 : 2);
            if (first >= 0 && Conversation.Children[first] is FrameworkElement question)
            {
                var top = question.TranslatePoint(new Point(0, 0), Conversation).Y;
                ConversationScroll.ScrollToVerticalOffset(Math.Max(0, top));
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Render()
    {
        TitleText.Text = L10n.T("assistant.title");
        SubtitleText.Text = L10n.T("assistant.subtitle");
        SubtitleText.Visibility = !_wide && !HasTalk && !_agentActive ? Visibility.Visible : Visibility.Collapsed;
        TitleText.FontSize = HasTalk || _agentActive ? 17 : 19;
        CloseButton.Content = L10n.T("btn.close");
        SendButton.Content = L10n.T("assistant.send");
        var placeholder = L10n.T(_agentActive || _listening ? "assistant.placeholder.agent" : "assistant.placeholder");
        PlaceholderText.Text = placeholder;
        AutomationProperties.SetName(QuestionBox, placeholder);
        AutomationProperties.SetName(this, TitleText.Text);

        var christmas = Cloud.ChristmasOffer.Announced;
        OfferTitle.Text = L10n.T(christmas ? "assistant.full.offer.title" : "assistant.full.title");
        OfferText.Text = L10n.T(christmas ? "assistant.full.offer.desc" : "assistant.full.desc");
        OfferButton.Content = L10n.T("assistant.full.action");

        CopyTalkButton.Content = L10n.T("assistant.talk.copy.short");
        SaveTalkButton.Content = L10n.T("assistant.talk.save.short");
        CopyTalkButton.ToolTip = L10n.T("assistant.talk.copy");
        SaveTalkButton.ToolTip = L10n.T("assistant.talk.save");
        System.Windows.Automation.AutomationProperties.SetName(CopyTalkButton, L10n.T("assistant.talk.copy"));
        System.Windows.Automation.AutomationProperties.SetName(SaveTalkButton, L10n.T("assistant.talk.save"));
        TranscriptActions.Visibility = _turns.Count > 0 && _privateFrom is null ? Visibility.Visible : Visibility.Collapsed;
        TranscriptStatus.Visibility = Visibility.Collapsed;

        _allSelected = _spans = false;
        _from = null;
        Conversation.Children.Clear();
        if (!_wide) AddIntro();
        ShowPhoneSummary();
        foreach (var turn in _turns.Skip(_privateFrom ?? 0))
        {
            if (turn.Line is { } line)
            {
                Conversation.Children.Add(AgentElement(line));
                continue;
            }
            if (turn.Written != "") Conversation.Children.Add(Question(turn.Topic is { } asked && turn.Written is null
                ? AssistantGuide.TopicText(asked, _personal) : turn.Written ?? ""));
            Conversation.Children.Add(turn.Topic is { } topic ? Answer(topic) : NoMatch());
        }
        RenderAgentState();
    }

    private void AddIntro()
    {
        var intro = new StackPanel();
        Conversation.Children.Add(intro);
        if (_agentActive || IsPrivate) return;
        if (!HasTalk)
        {
            intro.Children.Add(Text(L10n.T(_personal ? "assistant.start.personal" : "assistant.start.shop"),
                17, "FgBrush", FontWeights.SemiBold));
            intro.Children.Add(Text(string.Join(" ", L10n.T("assistant.step.1"), L10n.T("assistant.step.2"),
                L10n.T("assistant.step.3")), 14, "BodyDimBrush", margin: new Thickness(0, 6, 0, 0)));
        }
        if (_report is null) return;
        if (_coruja is { } coruja) intro.Children.Add(CorujaNotice(coruja));
        intro.Children.Add(Text(L10n.T("assistant.try"), 13, "FgBrush", FontWeights.SemiBold, new Thickness(0, HasTalk ? 0 : 16, 0, 6)));
        intro.Children.Add(Topics(AssistantGuide.SuggestedTopics(_report)));
        if (!HasTalk)
            intro.Children.Add(Text(L10n.T("assistant.safe"), 13, "BodyDimBrush", margin: new Thickness(0, 6, 0, 0)));
    }

    private StackPanel CorujaNotice(Install.CorujaFound coruja)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(Text(L10n.F(coruja.HasUpdate switch
        {
            true => "assistant.coruja.update",
            false => "assistant.coruja.current",
            null => "assistant.coruja.unknown",
        }, coruja.Version), 14, "FgBrush", FontWeights.SemiBold));
        if (coruja.HasUpdate != true) return panel;
        var button = new Button
        {
            Content = L10n.T("install.update"),
            Tag = "ativo",
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = !_agentActive,
        };
        button.SetResourceReference(StyleProperty, "TermStageButton");
        button.Click += (_, _) => CorujaUpdateRequested?.Invoke(this, EventArgs.Empty);
        panel.Children.Add(button);
        return panel;
    }

    private WrapPanel Topics(IEnumerable<AssistantTopic> topics)
    {
        var panel = new WrapPanel();
        foreach (var topic in topics)
        {
            var chip = new Button
            {
                Content = new TextBlock { Text = AssistantGuide.TopicText(topic, _personal), TextWrapping = TextWrapping.Wrap },
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 8),
                FontWeight = FontWeights.Normal,
            };
            chip.SetResourceReference(StyleProperty, "TermButton");
            AutomationProperties.SetName(chip, AssistantGuide.TopicText(topic, _personal));
            chip.Click += (_, _) => Ask(topic);
            panel.Children.Add(chip);
        }
        return panel;
    }

    private static Border Question(string text, double size = 14, bool isPrivate = false)
    {
        var bubble = new Border
        {
            Margin = new Thickness(36, 20, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = Readable(text, size, "FgBrush", isPrivate: isPrivate),
        };
        bubble.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        return bubble;
    }

    private StackPanel NoMatch()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(Text(L10n.T("assistant.nomatch"), 14, "FgBrush", margin: new Thickness(0, 0, 0, 10)));
        panel.Children.Add(Topics(Enum.GetValues<AssistantTopic>()));
        return panel;
    }

    private StackPanel Answer(AssistantTopic topic)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (_report is null) return panel;
        var answer = AssistantGuide.Answer(topic, _report, _canApply, _canTest);
        panel.Children.Add(Readable(answer.Text, 14, "FgBrush"));

        if (answer.Evidence.Count > 0)
        {
            panel.Children.Add(Text(L10n.T("assistant.evidence.title"), 13, "FgBrush", FontWeights.SemiBold, new Thickness(0, 12, 0, 4)));
            foreach (var evidence in answer.Evidence) panel.Children.Add(Evidence(evidence));
        }
        // Juntar uma peça ao orçamento é trabalho de loja: a um particular
        // explica-se o que é preciso, sem um botão que não lhe serve.
        if (answer.Proposal is { } proposal) panel.Children.Add(Proposal(proposal));
        return panel;
    }

    private Button Evidence(AssistantEvidence evidence)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(Text(evidence.Text, 14, "FgBrush"));
        var see = Text(L10n.T("assistant.see"), 13, "AccentTextBrush", FontWeights.SemiBold, new Thickness(10, 0, 0, 0));
        see.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(see, 1);
        content.Children.Add(see);
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
        };
        button.SetResourceReference(StyleProperty, "TermWideButton");
        AutomationProperties.SetName(button, evidence.Text + ". " + L10n.T("assistant.see"));
        button.Click += (_, _) => AreaRequested?.Invoke(this, evidence.Area);
        return button;
    }

    private Border Proposal(AssistantProposal proposal)
    {
        var body = new StackPanel();
        var fixes = proposal.Action is not (AssistantAction.RunTests or AssistantAction.InspectExterior or AssistantAction.SaveReport);
        body.Children.Add(Text(L10n.T(fixes ? "assistant.proposal" : "assistant.next"), 13, "BodyDimBrush"));
        body.Children.Add(Text(proposal.Title, 15, "FgBrush", FontWeights.SemiBold, new Thickness(0, 2, 0, 0)));
        if (proposal.Explanation.Length > 0)
            body.Children.Add(Text(proposal.Explanation, 14, "BodyDimBrush", margin: new Thickness(0, 4, 0, 0)));
        var shopOnly = proposal.Action is AssistantAction.AddScreenToQuote or AssistantAction.AddPortToQuote
            or AssistantAction.AddBatteryToQuote or AssistantAction.InspectExterior;
        if (proposal.ButtonText.Length > 0 && !(_personal && shopOnly))
        {
            var button = new Button
            {
                Content = proposal.ButtonText,
                Tag = "ativo",
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            button.SetResourceReference(StyleProperty, "TermStageButton");
            button.Click += (_, _) => ActionRequested?.Invoke(this, proposal.Action);
            body.Children.Add(button);
        }
        var card = new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(14, 12, 14, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        card.SetResourceReference(Border.BorderBrushProperty, "AccentTextBrush");
        return card;
    }

    private static TextBlock Text(string text, double size, string brush, FontWeight? weight = null, Thickness margin = default)
    {
        var block = new TextBlock
        {
            Text = DeviceValueText.KeepUnits(text),
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Margin = margin,
            TextWrapping = TextWrapping.Wrap,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    /// <summary>Uma mensagem da conversa: seleciona-se com o rato e copia-se com Ctrl+C.</summary>
    private static TextBox Readable(string text, double size, string brush, Thickness margin = default, bool isPrivate = false)
    {
        var box = new TextBox
        {
            Tag = isPrivate ? PrivateText : null,
            Text = DeviceValueText.KeepUnits(text),
            FontSize = size,
            // Com a conversa toda selecionada, as outras mensagens também se veem marcadas.
            IsInactiveSelectionHighlightEnabled = true,
            // O campo do Windows afasta o texto 2 px de cada lado.
            Margin = new Thickness(margin.Left - 2, margin.Top, margin.Right - 2, margin.Bottom),
        };
        box.SetResourceReference(StyleProperty, "ReadableText");
        box.SetResourceReference(ForegroundProperty, brush);
        return box;
    }

    private void Question_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = QuestionBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateComposer();
    }

    private void UpdateComposer()
    {
        var canWrite = !_agentActive || _nextMessage is not null;
        Composer.Visibility = canWrite ? Visibility.Visible : Visibility.Collapsed;
        QuestionBox.IsEnabled = canWrite;
        SendButton.IsEnabled = canWrite && _report is not null && !string.IsNullOrWhiteSpace(QuestionBox.Text);
    }

    private void Question_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        Submit();
    }

    private void Send_Click(object sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        var text = QuestionBox.Text.Trim();
        if (!SendButton.IsEnabled || text.Length == 0 || _report is null) { QuestionBox.Focus(); return; }
        QuestionBox.Clear();
        TakeMessage(text);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Offer_Click(object sender, RoutedEventArgs e) => AiRequested?.Invoke(this, EventArgs.Empty);
}
