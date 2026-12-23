using OficinaDiag.Devices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Presentation;

namespace OficinaDiag.Views;

/// <summary>
/// Ecrã Entregar DG-UX3. O resumo antes/agora é calculado no Core; os botões
/// continuam ligados aos fluxos já provados de exportação, cliente, etiqueta,
/// envio à loja e seguradora.
/// </summary>
public sealed partial class DeliveryView : UserControl
{
    private DeliveryPlan _plan = new(false, null, DateTimeOffset.Now, []);
    private bool _hasReport;
    private bool _personal;
    public event EventHandler? NextDeviceRequested;

    public event EventHandler? DeliverRequested;
    public event EventHandler? QrRequested;
    public event EventHandler? ExportRequested;
    public event EventHandler? LabelRequested;
    public event EventHandler? InsuranceRequested;

    public DeliveryView()
    {
        InitializeComponent();
        BuildSidebar();
        ApplyStaticTexts();
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStaticTexts;
            L10n.Changed += ApplyStaticTexts;
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyStaticTexts;
    }

    public void SetPlan(DeliveryPlan plan, bool hasReport, bool personal = false)
    {
        if (_personal != personal)
        {
            _personal = personal;
            BuildSidebar();
        }
        _plan = plan;
        _hasReport = hasReport;
        Build();
    }

    private void ApplyStaticTexts()
    {
        BeforeAfterTitle.Text = L10n.T("delivery.beforeafter");
        BeforeHeader.Text = L10n.T("delivery.before");
        NowHeader.Text = L10n.T("delivery.now");
        DeliverButton.Content = L10n.T("delivery.primary");
        DeliverHint.Text = L10n.T("delivery.primary.hint");
        BuildSidebar();
        Build();
    }

    private void Build()
    {
        if (RowsPanel is null) return;
        RowsPanel.Children.Clear();
        if (!_hasReport)
        {
            TitleText.Text = L10n.T("delivery.empty.title");
            SubtitleText.Text = L10n.T("delivery.empty.desc");
        }
        else if (_plan.HasPrevious)
        {
            bool Has(DeliveryVerdict verdict) => _plan.Rows.Any(r => r.Verdict == verdict);
            TitleText.Text = L10n.T(Has(DeliveryVerdict.Worsened) ? "ux.worse"
                : Has(DeliveryVerdict.Persistent) ? "ux.persistent"
                : Has(DeliveryVerdict.RetestNeeded) ? "ux.retest"
                : _plan.HasVerifiedImprovement ? "delivery.title.improved" : "delivery.title.compare");
            SubtitleText.Text = L10n.F("delivery.subtitle.compare",
                _plan.CurrentAt.LocalDateTime, _plan.PreviousAt?.LocalDateTime ?? _plan.CurrentAt.LocalDateTime);
        }
        else
        {
            TitleText.Text = L10n.T("delivery.title.pending");
            SubtitleText.Text = L10n.T("delivery.subtitle.noprev");
        }

        if (_plan.Rows.Count == 0)
        {
            RowsPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("delivery.norows"),
                Margin = new Thickness(16, 8, 16, 16),
                FontSize = 13,
                Foreground = (Brush)FindResource("DimBrush"),
            });
        }
        else
        {
            foreach (var row in _plan.Rows)
                RowsPanel.Children.Add(ComparisonRow(row));
        }

        DeliverButton.Visibility = DeliverHint.Visibility = _personal ? Visibility.Collapsed : Visibility.Visible;
        DeliverButton.IsEnabled = _hasReport;
        DeliverButton.Content = _plan.Delivered
            ? L10n.T("ux.next.device")
            : L10n.T("delivery.primary");
        DeliverHint.Text = _plan.Delivered
            ? L10n.F("delivery.delivered.hint", _plan.DeliveredAt ?? L10n.T("common.nodata"))
            : L10n.T("delivery.primary.hint");
    }

    private Border ComparisonRow(DeliveryRow row)
    {
        var grid = new Grid
        {
            Margin = new Thickness(16, 8, 16, 8),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Text = row.TestKey switch
            {
                "test.touch" => L10n.T("delivery.metric.touch"),
                "test.screen" => L10n.T("delivery.metric.image"),
                "test.edges" => L10n.T("delivery.metric.edges"),
                "perf.thermal" => L10n.T("delivery.metric.performanceheat"),
                "power.thermal" => L10n.T("delivery.metric.powerheat"),
                "battery.temperature" or "battery.temp" => L10n.T("delivery.metric.batteryheat"),
                "battery.health" => L10n.T("delivery.metric.batteryhealth"),
                "battery.capacity" => L10n.T("delivery.metric.batterycapacity"),
                _ => L10n.T(row.LabelKey),
            },
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("FgBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var before = new TextBlock
        {
            Text = DeviceValueText.Sentence(DeviceValueText.ForScreen(row.Before) ?? ""),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("DimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var nowPanel = new StackPanel();
        nowPanel.Children.Add(new TextBlock
        {
            Text = DeviceValueText.Sentence(DeviceValueText.ForScreen(row.Now) ?? ""),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = row.Improved ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(row.Improved ? "FgBrush" : "DimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (row.Verdict != DeliveryVerdict.Unchanged)
            nowPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("delivery.verdict." + row.Verdict.ToString().ToLowerInvariant()),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = (Brush)FindResource(row.Verdict == DeliveryVerdict.Verified
                    ? "SuccessTextBrush" : "DimBrush"),
            });
        Grid.SetColumn(before, 1);
        Grid.SetColumn(nowPanel, 2);
        grid.Children.Add(label);
        grid.Children.Add(before);
        grid.Children.Add(nowPanel);
        return new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = (Brush)FindResource("LineBrush"),
            Child = grid,
        };
    }

    private void BuildSidebar()
    {
        if (ActionsPanel is null) return;
        ActionsPanel.Children.Clear();
        AddSection(L10n.T(_personal ? "ux.personal.share" : "delivery.customer"));
        AddAction(L10n.T("delivery.report.title"), L10n.T("delivery.report.desc"),
            L10n.T("delivery.report.action"), (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty));
        AddAction(L10n.T("delivery.qr.title"), L10n.T(_personal ? "ux.personal.qr" : "delivery.qr.desc"),
            L10n.T("delivery.qr.action"), (_, _) => QrRequested?.Invoke(this, EventArgs.Empty), separator: false);
        if (_personal) return;
        AddSection(L10n.T("delivery.shop"));
        AddAction(L10n.T("delivery.label.title"), L10n.T("delivery.label.desc"),
            L10n.T("delivery.label.action"), (_, _) => LabelRequested?.Invoke(this, EventArgs.Empty), separator: false);
        AddSection(L10n.T("delivery.docs"));
        AddAction(L10n.T("delivery.insurance.title"), L10n.T("delivery.insurance.desc"),
            L10n.T("delivery.insurance.action"), (_, _) => InsuranceRequested?.Invoke(this, EventArgs.Empty),
            separator: false);
    }

    private void AddSection(string title)
    {
        ActionsPanel.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("DiagSectionTitle"),
            Margin = new Thickness(0, ActionsPanel.Children.Count == 0 ? 0 : 16, 0, 8),
        });
    }

    private void AddAction(string title, string description, string buttonText,
        RoutedEventHandler click, bool separator = true)
    {
        var grid = new Grid
        {
            Margin = new Thickness(0, 0, 0, separator ? 12 : 0),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("FgBrush"),
        });
        text.Children.Add(new TextBlock
        {
            Text = description,
            Margin = new Thickness(0, 3, 0, 0),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("DimBrush"),
        });
        var button = new Button
        {
            Content = buttonText,
            Style = (Style)FindResource("TermButton"),
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += click;
        Grid.SetColumn(button, 1);
        grid.Children.Add(text);
        grid.Children.Add(button);
        ActionsPanel.Children.Add(grid);
    }

    /// <summary>Abaixo de ~860 DIP a barra lateral passa para baixo — a tabela não esmaga as colunas.</summary>
    private void LayoutRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = LayoutRoot.ActualWidth < 860;
        GapColumn.Width = new GridLength(compact ? 0 : 18);
        SidebarColumn.Width = new GridLength(compact ? 0 : 316);
        Grid.SetColumn(SidebarCard, compact ? 0 : 2);
        Grid.SetRow(SidebarCard, compact ? 1 : 0);
        SidebarCard.Margin = compact ? new Thickness(0, 16, 0, 8) : new Thickness(0);
    }

    private void Deliver_Click(object sender, RoutedEventArgs e)
    {
        if (_plan.Delivered) NextDeviceRequested?.Invoke(this, EventArgs.Empty);
        else DeliverRequested?.Invoke(this, EventArgs.Empty);
    }

}
