using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Devices;

namespace OficinaDiag.Views;

/// <summary>
/// Separador Resolver do DG-UX3: apresenta as causas medidas e pré-seleciona
/// passos seguros. A execução real continua na receita auditada de manutenção.
/// </summary>
public sealed partial class ResolverView : UserControl
{
    private sealed class ActionRow
    {
        public required ResolverAction Action { get; init; }
        public required CheckBox Box { get; init; }
    }

    private readonly List<ActionRow> _actions = [];
    private ResolutionPlan _plan = ResolutionPlan.Empty;
    private bool _technician;
    private bool _personal;
    private bool _canApply;
    private bool _hasScan;
    private DeviceStatePresentation? _state;
    private DeviceReport? _report;
    private readonly Dictionary<ResolverAction, bool> _selection = [];

    public void SetContext(DeviceStatePresentation? state, DeviceReport? report)
    {
        if (_report?.CollectedAt != report?.CollectedAt || _report?.Device.Serial != report?.Device.Serial
            || _report?.Platform != report?.Platform)
        {
            _selection.Clear();
            PageScroll.ScrollToTop();
        }
        _state = state;
        _report = report;
    }

    public event EventHandler<IReadOnlyList<ResolverAction>>? ApplyRequested;
    public event EventHandler<string>? BudgetRequested;
    public event EventHandler? HistoryRequested;
    public event EventHandler? TechnicianInfoRequested;

    public ResolverView()
    {
        InitializeComponent();
        ApplyStaticTexts();
        SizeChanged += (_, _) =>
        {
            var low = Ui.ShellLayout.Low(ActualHeight);
            PageContent.Margin = new Thickness(22, low ? 6 : 14, 22, low ? 4 : 14);
            TitleText.FontSize = low ? 25 : 30;
            DescText.Margin = new Thickness(0, low ? 1 : 4, 0, low ? 6 : 12);
            Footer.Margin = new Thickness(0, low ? 4 : 10, 0, 0);
        };
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStaticTexts;
            L10n.Changed += ApplyStaticTexts;
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyStaticTexts;
    }

    public void SetPlan(ResolutionPlan plan, bool technician, bool canApply, bool hasScan, bool personal = false)
    {
        _plan = plan;
        if (_technician != technician) _selection.Remove(ResolverAction.ClearSelectedCaches);
        _technician = technician;
        _personal = personal;
        _canApply = canApply;
        _hasScan = hasScan;
        Build();
    }

    private void ApplyStaticTexts()
    {
        RemeasureText.Text = L10n.T("resolver.remeasure");
        LockedText.Text = L10n.T("resolver.locked");
        TechnicianLink.Content = L10n.T("resolver.technician.link");
        FooterText.Text = L10n.T("resolver.footer");
        HistoryLink.Content = L10n.T("resolver.history");
        ReviewButton.Content = L10n.T("resolver.review");
        AutomationProperties.SetName(TechnicianLink, L10n.T("resolver.technician.link"));
        AutomationProperties.SetName(HistoryLink, L10n.T("resolver.history"));
        Build();
    }

    private void ResolutionColumns_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 790;
        Grid.SetColumnSpan(FindingsPanel, narrow || ActionCards.Children.Count == 0 ? 3 : 1);
        Grid.SetColumn(ActionCards, narrow ? 0 : 2);
        Grid.SetColumnSpan(ActionCards, narrow ? 3 : 1);
        Grid.SetRow(ActionCards, narrow ? 1 : 0);
    }

    private void Build()
    {
        if (FindingsPanel is null) return;
        FindingsPanel.Children.Clear();
        ActionCards.Children.Clear();
        _actions.Clear();
        var hasFindings = _plan.HasSteps;
        TitleText.Text = _plan.Software.Any(f => f.Actions.Count > 0)
            ? L10n.T("resolver.title")
            : L10n.T("resolver.title.none");
        DescText.Text = L10n.T("resolver.desc");

        if (!hasFindings)
        {
            var (titleKey, descKey) = ResolutionPlanner.EmptyStateCopy(_hasScan,
                _report?.Results.Values.Any(c => c.Status is "warn" or "fail") == true);
            FindingsPanel.Children.Add(SimpleCard(
                L10n.T(titleKey), L10n.T(descKey)));
        }
        else
        {
            // A ordem é a dos números no desenho do telemóvel; o que não tem número vai no fim.
            var cards = _plan.Software.Select(f => (f.Key, Card: SoftwareCard(f)))
                .Concat(_plan.Hardware.Select(f => (f.Key, Card: HardwareCard(f))));
            foreach (var (_, card) in cards.OrderBy(c => MarkerNumber(c.Key) ?? int.MaxValue))
                FindingsPanel.Children.Add(card);
            var actions = ResolutionPlanner.ActionGroups(_plan, _technician);
            if (actions.Count > 0)
            {
                var card = Card();
                var panel = (StackPanel)card.Child;
                panel.Children.Add(new TextBlock
                {
                    Text = L10n.T("resolver.actions.title"),
                    Style = (Style)FindResource("DiagSectionTitle"),
                    Margin = new Thickness(0, 0, 0, 6),
                });
                foreach (var group in actions)
                {
                    var names = string.Join(", ", group.Findings.Select(x => x.Title).Distinct());
                    panel.Children.Add(ActionLine(group.Action, names));
                }
                ActionCards.Children.Add(card);
            }
        }
        if (_hasScan && _plan.Checks.Count > 0) FindingsPanel.Children.Add(ChecksCard());
        if (_hasScan && _plan.Maintenance.Count > 0) ActionCards.Children.Add(MaintenanceCard());

        Grid.SetColumnSpan(FindingsPanel, ResolutionColumns.ActualWidth < 790 || ActionCards.Children.Count == 0 ? 3 : 1);
        DescText.Visibility = _actions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LockedCard.Visibility = !_technician && _plan.HasTechnicianOnlySuggestion
            ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = _hasScan ? Visibility.Visible : Visibility.Collapsed;
        FooterText.Visibility = _personal ? Visibility.Collapsed : Visibility.Visible;
        UpdateApplyState();
    }

    private Border SimpleCard(string title, string summary)
    {
        var card = Card();
        var panel = (StackPanel)card.Child;
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("DiagSectionTitle"),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = summary,
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("DimBrush"),
        });
        return card;
    }

    private Border ChecksCard()
    {
        var card = Card();
        var panel = (StackPanel)card.Child;
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T("resolver.checks.title"),
            Style = (Style)FindResource("DiagSectionTitle"),
            Margin = new Thickness(0, 0, 0, 6),
        });
        foreach (var check in _plan.Checks)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(new StatusGlyph { Status = check.Status, Margin = new Thickness(0, 0, 10, 0) });
            var word = new TextBlock
            {
                Text = L10n.T("resolver.check.status." + check.Status),
                FontSize = 13.5,
                Margin = new Thickness(12, 0, 0, 0),
                Foreground = (Brush)FindResource("DimBrush"),
            };
            DockPanel.SetDock(word, Dock.Right);
            row.Children.Add(word);
            row.Children.Add(new TextBlock
            {
                Text = L10n.T(check.TitleKey),
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("FgBrush"),
            });
            panel.Children.Add(row);
        }
        return card;
    }

    private Border MaintenanceCard()
    {
        var card = Card();
        var panel = (StackPanel)card.Child;
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T("resolver.maintenance.title"),
            Style = (Style)FindResource("DiagSectionTitle"),
            Margin = new Thickness(0, 0, 0, 6),
        });
        foreach (var action in _plan.Maintenance) panel.Children.Add(ActionLine(action, null));
        return card;
    }

    private Border SoftwareCard(ResolverFinding finding)
    {
        var card = Card();
        var panel = (StackPanel)card.Child;
        panel.Children.Add(HeaderLine(finding.Title, MarkerNumber(finding.Key)));
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(finding.SummaryKey),
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("DimBrush"),
        });

        return card;
    }

    private Border HardwareCard(ResolverHardwareFinding finding)
    {
        var card = Card();
        var panel = (StackPanel)card.Child;
        panel.Children.Add(HeaderLine(L10n.T(finding.TitleKey), MarkerNumber(finding.Key)));
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(finding.SummaryKey),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = (Brush)FindResource("DimBrush"),
        });
        var saved = _report?.Results.ContainsKey(ResolutionPlanner.QuoteKey(finding.Key)) == true;
        var budget = new Button
        {
            Content = L10n.T(saved ? "resolver.budget.remove" : "resolver.hardware.budget"),
            Style = (Style)FindResource("TermButton"),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        budget.Click += (_, _) => BudgetRequested?.Invoke(this, finding.Key);
        AutomationProperties.SetName(budget, $"{budget.Content} · {L10n.T(finding.TitleKey)}");
        var line = new WrapPanel();
        if (saved)
        {
            line.Children.Add(new StatusGlyph { Status = "pass", Margin = new Thickness(0, 10, 6, 0) });
            line.Children.Add(new TextBlock
            {
                Text = L10n.T("resolver.quote.saved"), FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("SuccessTextBrush"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 12, 0),
            });
        }
        line.Children.Add(budget);
        panel.Children.Add(line);
        return card;
    }

    private Border Card() => new()
    {
        Margin = new Thickness(0, 0, 0, 10),
        Padding = new Thickness(14, 12, 14, 12),
        CornerRadius = new CornerRadius(8),
        Background = (Brush)FindResource("PanelBrush"),
        BorderBrush = (Brush)FindResource("LineBrush"),
        BorderThickness = new Thickness(1),
        Child = new StackPanel(),
    };

    private int? MarkerNumber(string key)
    {
        var titleKey = key switch
        {
            "screen" => "state.item.screen",
            "port" => "state.item.charging",
            "battery" or "battery-drain" => "state.item.battery",
            "thermal" => "state.item.thermal",
            "storage" => "state.item.storage",
            _ => ""
        };
        return titleKey.Length == 0 ? null : _state?.Markers.FirstOrDefault(m => m.Label == L10n.T(titleKey))?.Number;
    }

    private Grid HeaderLine(string heading, int? number)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource("MarkerBrush"),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock
            {
                Text = number?.ToString() ?? "",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("MarkerTextBrush"),
            },
        };
        badge.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
        grid.Children.Add(badge);
        var title = new TextBlock
        {
            Text = heading,
            Style = (Style)FindResource("DiagSectionTitle"),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        return grid;
    }

    /// <param name="findings">Problemas em que ajuda. null na manutenção livre, que nunca vem escolhida.</param>
    private Border ActionLine(ResolverActionPlan action, string? findings)
    {
        var border = new Border
        {
            Padding = new Thickness(0, 7, 0, 7),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = (Brush)FindResource("LineBrush"),
        };
        var box = new CheckBox
        {
            IsChecked = _selection.GetValueOrDefault(action.Action, findings is not null && !action.TechnicianOnly
                && action.Action != ResolverAction.DisableAnimations),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 0, 2),
        };
        AutomationProperties.SetName(box, L10n.T(action.TitleKey));
        var safety = L10n.T(action.TechnicianOnly ? "resolver.notreversible"
            : action.Reversible ? "resolver.reversible" : "resolver.safe");
        AutomationProperties.SetHelpText(box, $"{L10n.T(action.SummaryKey)} {safety}");
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = L10n.T(action.TitleKey),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("FgBrush"),
        });
        text.Children.Add(new TextBlock
        {
            Text = L10n.T(action.SummaryKey),
            Margin = new Thickness(0, 3, 0, 4),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("BodyDimBrush"),
        });
        var detail = new WrapPanel();
        detail.Children.Add(new TextBlock
        {
            Text = safety, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource(action.TechnicianOnly ? "WarningTextBrush" : "SuccessTextBrush"),
        });
        if (findings is not null)
            detail.Children.Add(new TextBlock
            {
                Text = L10n.F("resolver.action.for", findings), FontSize = 13,
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("DimBrush"),
            });
        text.Children.Add(detail);
        box.Content = text;
        box.Checked += (_, _) => { _selection[action.Action] = true; UpdateApplyState(); };
        box.Unchecked += (_, _) => { _selection[action.Action] = false; UpdateApplyState(); };
        border.Child = box;
        _actions.Add(new ActionRow { Action = action.Action, Box = box });
        return border;
    }

    private void UpdateApplyState()
    {
        if (ApplyCard is null) return;
        var count = _actions.Count(a => a.Box.IsChecked == true);
        ApplyCard.Visibility = _actions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.Content = count == 0 ? L10n.T("btn.apply") : count == 1
            ? L10n.T("resolver.apply.one")
            : L10n.F("resolver.apply.many", count);
        ApplyButton.IsEnabled = _hasScan && _canApply && count > 0;
        RemeasureText.Text = L10n.T(count == 0 ? "resolver.select" : _canApply ? "resolver.remeasure" : "ux.blocked");
        ApplyButton.ToolTip = ApplyButton.IsEnabled ? null : RemeasureText.Text;
        ToolTipService.SetShowOnDisabled(ApplyButton, true);
        AutomationProperties.SetName(ApplyButton, ApplyButton.Content.ToString());
        AutomationProperties.SetHelpText(ApplyButton, RemeasureText.Text);
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        if (_actions.Count == 0) return;
        _actions[0].Box.Focus();
        var top = ActionCards.TranslatePoint(new Point(), PageContent).Y;
        PageScroll.ScrollToVerticalOffset(Math.Max(0, top));
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!_canApply || !_hasScan) return;
        var selected = _actions.Where(a => a.Box.IsChecked == true)
            .Select(a => a.Action).Distinct().ToList();
        if (selected.Count > 0) ApplyRequested?.Invoke(this, selected);
    }

    private void History_Click(object sender, RoutedEventArgs e) =>
        HistoryRequested?.Invoke(this, EventArgs.Empty);

    private void TechnicianLink_Click(object sender, RoutedEventArgs e) =>
        TechnicianInfoRequested?.Invoke(this, EventArgs.Empty);
}
