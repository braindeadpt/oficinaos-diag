using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;

namespace OficinaDiag.Views;

/// <summary>Ecrã Estado do redesenho — as três camadas sobre os resultados reais do scan.</summary>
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
        AiOffer.ActionRequested += (_, _) => AiRequested?.Invoke(this, EventArgs.Empty);
        LogDetails.Opened += (_, _) => LogRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private string? _reportId;
    private string _next = "export";
    public event EventHandler<string>? NextRequested;

    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke(this, _next);

    internal void ConfigureNext(DeviceStatePresentation state, bool connected, bool editable, UserProfile profile)
    {
        var problem = state.Items.FirstOrDefault(i => i.Status is "fail" or "warn");
        var missing = state.Items.FirstOrDefault(i => i.CanTest);
        var needsTouch = problem?.Key is "test.touch" or "test.screen" or "test.edges";
        (_next, var label) = connected && needsTouch ? ("tests", "ux.repeat")
            : problem is not null && profile != UserProfile.Particular ? ("resolver", "ux.action")
            : connected && missing is not null && !missing.Key.StartsWith("checklist.", StringComparison.Ordinal)
                ? ("tests", "ux.tests")
            : editable && state.AspectGrade.Provisional && profile != UserProfile.Particular ? ("inspect", "ux.inspect")
            : profile == UserProfile.Particular ? ("export", "state.action.save")
            : ("client", "header.showclient");
        NextLabel.Text = L10n.T(label);
        AutomationProperties.SetName(NextButton, NextLabel.Text);
        Verdict.ShowAspectAction = editable && state.AspectGrade.Provisional && _next != "inspect" && profile != UserProfile.Particular;
        SaveButton.Visibility = profile == UserProfile.Particular ? Visibility.Collapsed : Visibility.Visible;
        if (_reportId != state.ReportId)
        {
            PageScroll.ScrollToTop();
            Statuses.CollapseDetails();
        }
        _reportId = state.ReportId;
    }

    public event EventHandler? RepairRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? RescanRequested;
    public event EventHandler? WorkbenchRequested;
    public event EventHandler? AiRequested;
    public event EventHandler? ChecklistRequested;
    public event EventHandler<StatusRowData>? TestRequested;
    public event EventHandler? LogRefreshRequested;


    private void State_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 820;
        PhoneViewport.Width = ActualWidth < 1200 ? 148 : 194;
        MapPanel.Width = ActualWidth < 1200 ? 206 : 226;
        ContentLayout.ColumnDefinitions.Clear();
        ContentLayout.RowDefinitions.Clear();
        if (narrow)
        {
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition());
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // O veredicto e as ações são o que interessa num ecrã estreito:
            // vêm primeiro e o mapa passa para baixo — ao contrário, o
            // telemóvel ocupava o primeiro ecrã inteiro antes do veredicto.
            Grid.SetRow(DetailPanel, 0);
            Grid.SetColumn(DetailPanel, 0);
            Grid.SetRow(MapPanel, 1);
            Grid.SetColumn(MapPanel, 0);
            MapPanel.Margin = new Thickness(0, 18, 0, 0);
        }
        else
        {
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition());
            ContentLayout.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(MapPanel, 0);
            Grid.SetColumn(MapPanel, 0);
            Grid.SetRow(DetailPanel, 0);
            Grid.SetColumn(DetailPanel, 2);
            MapPanel.Margin = new Thickness(0);
        }
    }

    private void ApplyStrings()
    {
        MoreDetails.Header = L10n.T("ux6.more");
        RepairButton.Content = L10n.T("state.action.repair");
        SaveButton.Content = L10n.T("state.action.save");
        RescanButton.Content = L10n.T("state.action.rescan");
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
    public void SetState(DeviceStatePresentation state, string logText, string? operatorName,
        string appVersion, string deviceFamily, bool technicianMode)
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
        FactsList.ItemsSource = state.Facts;

        var attention = state.Items
            .Where(i => i.Status is "warn" or "fail" && i.Zone is not null)
            .ToList();
        Statuses.ItemsSource = state.Items.Select(item =>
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

        if (state.AiOfferTitle is null)
        {
            AiOffer.Visibility = Visibility.Collapsed;
        }
        else
        {
            AiOffer.Visibility = Visibility.Visible;
            AiOffer.Title = state.AiOfferTitle;
            AiOffer.Description = state.AiOfferDescription ?? "";
            AiOffer.PriceText = L10n.T("btn.ai");
            AiOffer.IsPromotionalPrice = false;
            AiOffer.ActionText = L10n.T("state.ai.action");
        }

        TechnicalDetails.Title = L10n.T("state.action.technical");
        TechnicalDetails.DetailsText = string.Join(Environment.NewLine, state.TechnicalLines);
        TechnicalDetails.IsOpen = technicianMode;
        MoreDetails.IsExpanded = technicianMode;
        LogDetails.Title = L10n.T("home.techlog");
        LogDetails.DetailsText = logText;
        LogDetails.Visibility = technicianMode ? Visibility.Visible : Visibility.Collapsed;
        LogDetails.IsOpen = false;
        WorkbenchButton.Visibility = technicianMode ? Visibility.Visible : Visibility.Collapsed;

        ReportIdText.Text = L10n.F("state.footer.report", state.ReportId);
        OperatorText.Text = string.IsNullOrWhiteSpace(operatorName)
            ? ""
            : L10n.F("state.footer.operator", operatorName);
        OperatorText.Visibility = string.IsNullOrWhiteSpace(operatorName) ? Visibility.Collapsed : Visibility.Visible;
        DateText.Text = state.CollectedAt.LocalDateTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
        VersionText.Text = L10n.F("state.footer.version", appVersion);
    }

    public void SetAiEnabled(bool enabled) => AiOffer.IsEnabled = enabled;

    private void Repair_Click(object sender, RoutedEventArgs e) =>
        RepairRequested?.Invoke(this, EventArgs.Empty);

    private void Save_Click(object sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    private void Rescan_Click(object sender, RoutedEventArgs e) =>
        RescanRequested?.Invoke(this, EventArgs.Empty);

    private void Workbench_Click(object sender, RoutedEventArgs e) =>
        WorkbenchRequested?.Invoke(this, EventArgs.Empty);

}
