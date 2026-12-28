using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Ui;

namespace OficinaDiag.Views;

/// <summary>
/// Diagnóstico de um telemóvel: a lista de áreas à esquerda e, ao lado, o
/// resumo ou a página da área escolhida. Só mostra o que o relatório tem.
/// </summary>
public partial class StateView : UserControl
{
    public StateView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            L10n.Changed += ApplyStrings;
            ApplyStrings();
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
        Statuses.TestRequested += (_, item) => TestRequested?.Invoke(this, item);
        Verdict.AspectActionRequested += (_, _) => ChecklistRequested?.Invoke(this, EventArgs.Empty);
        Areas.Selected += (_, area) => ShowArea(area);
        WatchPanel.ServiceRequested += (_, _) => WatchServiceRequested?.Invoke(this, EventArgs.Empty);
        WatchPanel.CloseRequested += (_, _) =>
        {
            ShowArea(null);
            WatchButton.Focus();
        };
        AreaDetail.AssistantRequested += (_, topic) => AssistantRequested?.Invoke(this, topic);
        AreaDetail.TestRequested += (_, area) =>
        {
            if (area.NeedsInspection) ChecklistRequested?.Invoke(this, EventArgs.Empty);
            else TestRequested?.Invoke(this, new StatusRowData(area.Status, area.Title, area.Summary));
        };
        LogDetails.Opened += (_, _) => LogRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private string? _reportId;
    private string _next = "export";
    private IReadOnlyList<DeviceAreaView> _areas = [];
    private DeviceArea? _selected;
    private bool _watchOpen;
    private bool _technician;
    private bool _connected;
    private bool _editable;
    public event EventHandler<string>? NextRequested;

    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke(this, _next);

    // O aviso de ligação passa a ter a ação principal. As ações do relatório continuam acessíveis.
    internal void SetSessionPriority(bool priority) => NextButton.Tag = priority ? null : "ativo";

    internal void ConfigureNext(DeviceStatePresentation state, bool connected, bool editable, UserProfile profile, bool hasSteps)
    {
        var problem = state.Items.FirstOrDefault(i => i.Status is "fail" or "warn");
        var missing = state.Items.FirstOrDefault(i => i.CanTest);
        var needsTouch = problem?.Key is "test.touch" or "test.screen" or "test.edges";
        (_next, var label) = connected && needsTouch ? ("tests", "ux.repeat")
            : problem is not null && hasSteps && profile != UserProfile.Particular ? ("resolver", "ux.action")
            : connected && missing is not null && !missing.Key.StartsWith("checklist.", StringComparison.Ordinal)
                ? ("tests", "ux.tests")
            : editable && state.AspectGrade.Provisional && profile != UserProfile.Particular ? ("inspect", "ux.inspect")
            : profile == UserProfile.Particular ? ("export", "state.action.save")
            : ("delivery", "nav.prepareDelivery");
        NextLabel.Text = L10n.T(label);
        NextArrow.Visibility = _next is "resolver" or "delivery" or "inspect" ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(NextButton, NextLabel.Text);
        Verdict.ShowAspectAction = editable && state.AspectGrade.Provisional && _next != "inspect" && profile != UserProfile.Particular;
        SaveButton.Visibility = profile == UserProfile.Particular ? Visibility.Collapsed : Visibility.Visible;
        if (_reportId != state.ReportId)
        {
            Statuses.CollapseDetails();
            _selected = null;
            _watchOpen = false;
            PageScroll.ScrollToTop();
        }
        _reportId = state.ReportId;
        _connected = connected;
        _editable = editable;
        RenderSelection();
    }

    public event EventHandler? RepairRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? RescanRequested;
    public event EventHandler? WorkbenchRequested;
    public event EventHandler<AssistantTopic>? AssistantRequested;
    public event EventHandler? ChecklistRequested;
    public event EventHandler<StatusRowData>? TestRequested;
    public event EventHandler? LogRefreshRequested;


    private void State_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    /// <summary>Abre uma área; null volta ao resumo.</summary>
    public void ShowArea(DeviceArea? area)
    {
        _selected = area is { } wanted && _areas.Any(a => a.Area == wanted) ? area : null;
        _watchOpen = false;
        RenderSelection();
        PageScroll.ScrollToTop();
        if (_selected is not null) AreaDetail.PlayInside();
    }

    /// <summary>
    /// Fim de uma leitura: o telemóvel vai do ecrã inicial para o seu lugar no resumo e
    /// cada problema acende junto com a sua linha. Só corre uma vez, a seguir à leitura.
    /// </summary>
    /// <param name="from">Onde estava o telemóvel, em coordenadas de <paramref name="relativeTo"/>.</param>
    public void PlayReveal(Rect from, Visual relativeTo)
    {
        if (SummaryPanel.Visibility != Visibility.Visible || !Motion.Allowed(this)) return;
        UpdateLayout();
        var start = 80.0;
        if (!from.IsEmpty && PhoneFlight.Start(this, PhoneViewport,
                relativeTo.TransformToVisual(this).TransformBounds(from), 520))
        {
            Motion.Play(DetailPanel, OpacityProperty, 0, 1, 260, 240);
            start = 560;
        }
        Map.PlayMarkers(Statuses.PlayReveal(start));
    }

    public DeviceArea? SelectedArea => _selected;

    public event EventHandler? WatchServiceRequested;

    /// <summary>
    /// O botão chama a atenção sem dizer o que se encontrou: quem trouxe o telemóvel
    /// pode estar a olhar para o ecrã.
    /// </summary>
    /// <param name="quiet">O serviço fechou-se à pressa: o botão deixa de chamar a atenção até à próxima leitura.</param>
    internal void SetWatch(WatchPage page, bool service = false, bool quiet = false)
    {
        WatchPanel.SetPage(page, service);
        var review = page.Glyph == "warn" && !quiet;
        WatchButton.SetResourceReference(StyleProperty, review ? "TermStageButton" : "TermButton");
        WatchButton.Tag = review ? "ativo" : null;
        AutomationProperties.SetItemStatus(WatchButton, review ? L10n.T("watch.review") : "");
    }

    internal void ShowWatch()
    {
        ShowArea(null);
        _watchOpen = true;
        RenderSelection();
        WatchPanel.FocusBack();
    }

    private void Watch_Click(object sender, RoutedEventArgs e) => ShowWatch();

    private void RenderSelection()
    {
        Areas.Mark(_selected);
        var area = _areas.FirstOrDefault(a => a.Area == _selected);
        // A inspeção física não precisa do cabo; os testes no telemóvel, sim.
        if (area is not null)
            AreaDetail.SetArea(area, _technician, area.NeedsInspection ? _editable : _connected);
        AreaDetail.Visibility = area is null ? Visibility.Collapsed : Visibility.Visible;
        SummaryPanel.Visibility = area is null && !_watchOpen ? Visibility.Visible : Visibility.Collapsed;
        WatchPanel.Visibility = _watchOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Em ecrãs baixos a lista das áreas já enche a altura: os dois botões partilham a linha,
    /// com nomes curtos. O nome inteiro fica na dica e para quem usa leitor de ecrã.
    /// </summary>
    private void LayoutFooter(bool paired)
    {
        FooterPair.Columns = paired ? 2 : 1;
        WatchButton.Margin = paired ? new Thickness(0, 0, 3, 0) : new Thickness(0, 0, 0, 3);
        RescanButton.Margin = paired ? new Thickness(3, 0, 0, 0) : new Thickness(0, 3, 0, 0);
        WatchButton.Content = L10n.T(paired ? "watch.title.short" : "watch.title");
        RescanButton.Content = L10n.T(paired ? "state.action.rescan.short" : "state.action.rescan");
        WatchButton.ToolTip = paired ? L10n.T("watch.title") : null;
        RescanButton.ToolTip = paired ? L10n.T("state.action.rescan") : null;
    }

    private void ApplyResponsiveLayout()
    {
        if (ActualWidth <= 0) return;
        AreasColumn.Width = new GridLength(ShellLayout.AreasWidth(ActualWidth));
        var width = ActualWidth - AreasColumn.Width.Value - 44;
        // Estreito: veredicto e ações primeiro, telemóvel e dados por baixo.
        // Médio: telemóvel ao lado do veredicto. Largo: os dados ganham coluna.
        var side = width >= 600;
        var low = ShellLayout.Low(ActualHeight);
        var wide = width >= (low ? 1040 : 860);
        var tall = ShellLayout.Tall(ActualHeight);
        Areas.Low = AreaDetail.Low = Verdict.Low = Statuses.Low = low;
        foreach (Button action in Actions.Children)
        {
            action.MinHeight = low ? 38 : 44;
            var sides = low ? 12 : action == NextButton ? 18 : 16;
            action.Padding = new Thickness(sides, low ? 6 : 9, sides, low ? 6 : 9);
        }
        ContentLayout.Margin = new Thickness(22, low ? 10 : 18, 22, low ? 4 : 18);
        Statuses.Margin = new Thickness(0, low ? 6 : 14, 0, 0);
        // Cada botão traz 8 de margem à direita; a do último não conta para a largura.
        Actions.Margin = new Thickness(0, low ? 6 : 14, -8, 0);
        MoreDetails.Margin = new Thickness(0, low ? -6 : 14, 0, 0);
        PhoneViewport.Width = width >= 1040 ? 196 : low ? 132 : 158;
        // Sem coluna própria e sem altura, os dados do telemóvel passam para «Mais opções».
        Move(FactsPanel, wide || tall ? SummaryTop : FactsHost);
        // As medições resumidas aproveitam o espaço por baixo do telemóvel.
        var below = side && !tall;
        Move(MeasuresPanel, below ? MeasuresHost : SummaryPanel, 1);
        MeasuresPanel.Margin = new Thickness(0, below ? 12 : 8, 0, 0);
        MeasuresTitle.Visibility = below ? Visibility.Collapsed : Visibility.Visible;
        MapPanel.Width = below ? Math.Max(PhoneViewport.Width, 164) : double.NaN;
        // A Bancada já tem separador próprio; o atalho só fica quando não tira altura à lista.
        WorkbenchButton.Visibility = _technician && tall ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Padding = WatchButton.Padding = new Thickness(8, low ? 4 : 7, 8, low ? 4 : 7);
        LayoutFooter(low && AreasColumn.Width.Value >= 236);
        Areas.Margin = low ? new Thickness(8, 5, 8, 2) : new Thickness(8, 10, 8, 4);
        AreasFooter.Margin = low ? new Thickness(10, 5, 10, 6) : new Thickness(10, 8, 10, 10);
        SummaryTop.ColumnDefinitions.Clear();
        SummaryTop.RowDefinitions.Clear();
        SummaryTop.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SummaryTop.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (side)
        {
            SummaryTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SummaryTop.ColumnDefinitions.Add(new ColumnDefinition());
            if (wide) SummaryTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width >= 1040 ? 300 : 262) });
            Place(MapPanel, 0, 0, 1, new Thickness(0, 0, low ? 18 : 26, 0));
            Place(DetailPanel, 0, 1, 1, default);
            if (wide) Place(FactsPanel, 0, 2, 1, new Thickness(width >= 1040 ? 32 : 24, 0, 0, 0));
            else Place(FactsPanel, 1, 0, 2, new Thickness(0, 20, 0, 0));
        }
        else
        {
            SummaryTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SummaryTop.ColumnDefinitions.Add(new ColumnDefinition());
            Place(DetailPanel, 0, 0, 2, default);
            Place(MapPanel, 1, 0, 1, new Thickness(0, 20, 22, 0));
            Place(FactsPanel, 1, 1, 1, new Thickness(0, 20, 0, 0));
        }
        FactsList.ItemsPanel = (ItemsPanelTemplate)Resources[wide ? "OneColumn" : width >= 810 ? "ThreeColumns" : "TwoColumns"];
        if (_briefMeasures == tall) RenderMeasures();
        Measures.Columns = below ? 1 : ShellLayout.MeasureColumns(width, Measures.Children.Count, _briefMeasures);
        foreach (Button card in Measures.Children)
        {
            card.Margin = below ? new Thickness(0, 0, 0, 7) : new Thickness(0, 0, 12, 12);
            card.Padding = below ? new Thickness(7, 6, 7, 9) : new Thickness(16, 12, 16, 12);
        }
    }

    private bool _briefMeasures;

    private static void Move(FrameworkElement element, Panel host, int index = 0)
    {
        if (element.Parent == host) return;
        ((Panel)element.Parent).Children.Remove(element);
        host.Children.Insert(index < host.Children.Count ? index : host.Children.Count, element);
    }

    private static void Place(FrameworkElement element, int row, int column, int span, Thickness margin)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        element.Margin = margin;
    }

    /// <summary>As medições com números, cada uma um atalho para a página da sua área.</summary>
    private void RenderMeasures()
    {
        Measures.Children.Clear();
        _briefMeasures = !ShellLayout.Tall(ActualHeight);
        foreach (var area in _areas.Where(a => a.Chart is { Parts.Count: > 0 }))
        {
            var chart = new AreaChartView();
            var body = new StackPanel();
            if (_briefMeasures) chart.SetBrief(area.Title, area.Chart!);
            else
            {
                chart.Margin = new Thickness(0, 10, 0, 0);
                chart.SetChart(area.Chart);
                var title = new TextBlock { Text = area.Title, FontSize = 14, FontWeight = FontWeights.SemiBold };
                title.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
                body.Children.Add(title);
            }
            body.Children.Add(chart);
            var card = new Button
            {
                Content = body,
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            card.SetResourceReference(StyleProperty, "TermWideButton");
            AutomationProperties.SetName(card, $"{area.Title}. {AutomationProperties.GetName(chart)}");
            card.Click += (_, _) => ShowArea(area.Area);
            Measures.Children.Add(card);
        }
        MeasuresPanel.Visibility = Measures.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyStrings()
    {
        MoreDetails.Header = L10n.T("ux6.more");
        FactsTitle.Text = L10n.T("state.device.title");
        MeasuresTitle.Text = L10n.T("status.group.measurements");
        RepairButton.Content = L10n.T("state.action.repair");
        SaveButton.Content = L10n.T("state.action.save");
        SaveButton.ToolTip = L10n.T("nav.saveFull");
        LayoutFooter(FooterPair.Columns == 2);
        AutomationProperties.SetName(WatchButton, L10n.T("watch.title"));
        WorkbenchButton.Content = L10n.T("state.action.workbench");
        AutomationProperties.SetName(RepairButton, L10n.T("state.action.repair"));
        AutomationProperties.SetName(SaveButton, L10n.T("state.action.save"));
        AutomationProperties.SetName(RescanButton, L10n.T("state.action.rescan"));
        AutomationProperties.SetName(WorkbenchButton, L10n.T("state.action.workbench"));
    }

    public bool LogIsOpen => LogDetails.IsOpen;

    /// <summary>
    /// Disponibilidade do «Repetir diagnóstico» — sincronizada pela janela
    /// nas transições USB. Sem isto o botão ficava clicável com o aparelho
    /// em fastboot/recovery e a repetição substituía o relatório aberto por
    /// uma leitura «sem resposta».
    /// </summary>
    public bool ScanCapable
    {
        get => RescanButton.IsEnabled;
        set => RescanButton.IsEnabled = value;
    }

    public void SetLogText(string logText) => LogDetails.DetailsText = logText;

    /// <summary>Preenche o ecrã a partir do view-model já reduzido a linguagem simples.</summary>
    public void SetState(DeviceStatePresentation state, IReadOnlyList<DeviceAreaView> areas,
        IReadOnlyList<DeviceFact> identity, string logText, string? operatorName, string appVersion,
        string deviceFamily, bool technicianMode)
    {
        Verdict.FunctionalGrade = state.FunctionalGrade.Letter;
        Verdict.AspectGrade = state.AspectGrade.Letter;
        Verdict.FunctionalProvisional = state.FunctionalGrade.Provisional;
        Verdict.AspectProvisional = state.AspectGrade.Provisional;
        Verdict.Headline = state.Headline;
        Verdict.Subtitle = state.Subtitle;
        Verdict.ShowAspectAction = state.AspectGrade.Provisional;

        Map.DeviceFamily = deviceFamily;
        Map.ShowProgress(state.Tested, state.Total);
        Map.Markers = state.Markers
            .Select(m => new PhoneMapMarker(m.Zone, m.Number, m.Label, m.X, m.Y))
            .ToList();
        _areas = areas;
        _technician = technicianMode;
        if (_selected is { } open && areas.All(a => a.Area != open)) _selected = null;
        Areas.SetAreas(areas, _selected);
        FactsList.ItemsSource = identity.Count > 0 ? identity : state.Facts;
        RenderMeasures();
        ApplyResponsiveLayout();

        var attention = state.Items
            .Where(i => i.Status is "warn" or "fail" && i.Zone is not null)
            .ToList();
        // O que está bem já se vê na lista de áreas; aqui ficam os problemas e o que falta.
        Statuses.ItemsSource = state.Items.Where(i => i.Status is "warn" or "fail" or "skipped").Select(item =>
        {
            var attentionIndex = attention.FindIndex(x => ReferenceEquals(x, item));
            int? marker = attentionIndex >= 0 && attentionIndex < state.Markers.Count
                ? state.Markers[attentionIndex].Number
                : null;
            return new StatusRowData(
                item.Status,
                item.Title,
                item.Summary,
                item.Detail,
                item.CanTest,
                marker,
                item.Key);
        }).ToList();

        TechnicalDetails.Title = L10n.T("state.action.technical");
        TechnicalDetails.DetailsText = string.Join(Environment.NewLine, state.TechnicalLines);
        TechnicalDetails.IsOpen = technicianMode;
        LogDetails.Title = L10n.T("home.techlog");
        LogDetails.DetailsText = logText;
        LogDetails.Visibility = technicianMode ? Visibility.Visible : Visibility.Collapsed;
        LogDetails.IsOpen = false;

        ReportIdText.Text = L10n.F("state.footer.report", state.ReportId);
        OperatorText.Text = string.IsNullOrWhiteSpace(operatorName)
            ? ""
            : L10n.F("state.footer.operator", operatorName);
        OperatorText.Visibility = string.IsNullOrWhiteSpace(operatorName) ? Visibility.Collapsed : Visibility.Visible;
        DateText.Text = state.CollectedAt.LocalDateTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
        VersionText.Text = L10n.F("state.footer.version", appVersion);
    }

    private void Repair_Click(object sender, RoutedEventArgs e) =>
        RepairRequested?.Invoke(this, EventArgs.Empty);

    private void Save_Click(object sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    private void Rescan_Click(object sender, RoutedEventArgs e) =>
        RescanRequested?.Invoke(this, EventArgs.Empty);

    private void Workbench_Click(object sender, RoutedEventArgs e) =>
        WorkbenchRequested?.Invoke(this, EventArgs.Empty);

}
