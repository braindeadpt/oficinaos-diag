using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OficinaDiag.Components;

/// <summary>Dados de uma linha do StatusGrid — a UI decide a apresentação pelo Status.</summary>
public sealed record StatusRowData(
    string Status,
    string Title,
    string Summary,
    string Detail = "",
    bool ShowTestAction = false,
    int? MarkerNumber = null,
    string? Key = null);

/// <summary>
/// As camadas de estado do redesenho: problemas em linhas expansíveis primeiro;
/// o que está bem e o que falta testar depois, numa grelha compacta de três colunas.
/// </summary>
public partial class StatusGrid : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(StatusGrid),
            new PropertyMetadata(null, OnItemsChanged));

    public StatusGrid()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= Render;
            L10n.Changed += Render;
            // Voltar a desenhar sem motivo apagava a animação que estivesse a correr.
            if (_language != L10n.Current) Render();
        };
        Unloaded += (_, _) => L10n.Changed -= Render;
    }

    private bool _low;

    /// <summary>Linhas mais juntas e o que falta testar numa só linha, para ecrãs baixos.</summary>
    public bool Low
    {
        set
        {
            if (_low == value) return;
            _low = value;
            foreach (var row in AttentionList.Children.OfType<StatusRow>()) row.Low = value;
            foreach (var text in CompactGrid.Children.OfType<Grid>().SelectMany(item => item.Children.OfType<WrapPanel>()))
                Fit(text);
        }
    }

    private void Fit(WrapPanel text)
    {
        text.Orientation = _low ? Orientation.Horizontal : Orientation.Vertical;
        ((TextBlock)text.Children[0]).Margin = new Thickness(0, 0, _low ? 10 : 0, 0);
    }

    public event EventHandler<StatusRowData>? TestRequested;

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusGrid)d).Render();

    /// <summary>
    /// As linhas dos problemas entram uma a uma. Devolve o instante de cada número,
    /// para o marcador do telemóvel acender junto com a sua linha.
    /// </summary>
    internal IReadOnlyDictionary<int, double> PlayReveal(double start)
    {
        var rows = AttentionList.Children.OfType<StatusRow>().ToList();
        // Com muitos problemas o intervalo encurta: a lista nunca demora mais de segundo e meio.
        var step = Math.Min(300, 1500.0 / Math.Max(1, rows.Count));
        var times = new Dictionary<int, double>();
        for (var i = 0; i < rows.Count; i++)
        {
            var at = start + i * step;
            if (rows[i].MarkerNumber is { } number) times[number] = at;
            if (!Motion.Allowed(this)) continue;
            var offset = new TranslateTransform();
            rows[i].RenderTransform = offset;
            Motion.Play(rows[i], OpacityProperty, 0, 1, 280, at);
            Motion.Play(offset, TranslateTransform.YProperty, 8, 0, 280, at);
        }
        return times;
    }

    internal void CollapseDetails()
    {
        PassedItems.Visibility = MeasurementItems.Visibility = Visibility.Collapsed;
        UpdateDisclosures();
    }

    private void Passed_Click(object sender, RoutedEventArgs e)
    {
        PassedItems.Visibility = PassedItems.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateDisclosures();
    }

    private void Measurements_Click(object sender, RoutedEventArgs e)
    {
        MeasurementItems.Visibility = MeasurementItems.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateDisclosures();
    }

    private void UpdateDisclosures()
    {
        PassedAction.Text = L10n.T(PassedItems.Visibility == Visibility.Visible ? "ux6.hide" : "ux6.viewAll");
        AutomationProperties.SetName(PassedToggle, PassedSummary.Text + ", " + PassedAction.Text);
        var open = MeasurementItems.Visibility == Visibility.Visible;
        MeasurementsText.Text = L10n.T("status.group.measurements");
        MeasurementsChevron.Data = Geometry.Parse(open ? "M2,8 L6,4 L10,8" : "M2,4 L6,8 L10,4");
        AutomationProperties.SetName(MeasurementsToggle,
            MeasurementsText.Text + ", " + L10n.T(open ? "ux6.hide" : "ux6.viewAll"));
    }

    private string? _language;

    private void Render()
    {
        _language = L10n.Current;
        AttentionHeader.Text = L10n.T("status.group.attention");
        AttentionList.Children.Clear();
        CompactGrid.Children.Clear();
        CompactGrid.RowDefinitions.Clear();

        var items = ItemsSource?.Cast<StatusRowData>().ToList() ?? [];
        var attention = items.Where(i => i.Status is "warn" or "fail").ToList();
        var pending = items.Where(i => i.Status == "skipped").ToList();
        PassedItems.Children.Clear();
        MeasurementItems.Children.Clear();
        foreach (var item in items.Where(i => i.Status is not ("warn" or "fail" or "skipped")))
            (item.Status == "pass" ? PassedItems : MeasurementItems).Children.Add(CompactItem(item));
        int passed = PassedItems.Children.Count;
        PassedToggle.Visibility = passed > 0 ? Visibility.Visible : Visibility.Collapsed;
        MeasurementsToggle.Visibility = MeasurementItems.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PassedSummary.Text = passed == 1 ? L10n.T("ux6.passedOne") : L10n.F("ux6.passedMany", passed);
        UpdateDisclosures();

        for (var i = 0; i < attention.Count; i++)
        {
            var item = attention[i];
            if (i > 0)
            {
                var separator = new Border { Height = 1 };
                separator.SetResourceReference(Border.BackgroundProperty, "LineBrush");
                AttentionList.Children.Add(separator);
            }
            var row = new StatusRow
            {
                Status = item.Status,
                Title = item.Title,
                Summary = item.Summary,
                Detail = item.Detail,
                ShowTestAction = item.ShowTestAction,
                ReserveMarker = attention.Any(a => a.MarkerNumber is not null),
                MarkerNumber = item.MarkerNumber,
                OuterBorder = false,
                IsExpanded = false,
                Low = _low,
            };
            row.TestRequested += (_, _) => TestRequested?.Invoke(this, item);
            AttentionList.Children.Add(row);
        }

        var nextRow = 0;
        if (pending.Count > 0)
        {
            CompactGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var header = new TextBlock
            {
                Text = L10n.T("status.group.pending"),
                Style = (Style)FindResource("DiagSectionTitle"),
                Margin = new Thickness(0, attention.Count == 0 ? 0 : 8, 0, 3)
            };
            Grid.SetRow(header, nextRow++);
            Grid.SetColumnSpan(header, 3);
            CompactGrid.Children.Add(header);
            for (var i = 0; i < pending.Count; i++)
            {
                if (i % 3 == 0)
                    CompactGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var element = CompactItem(pending[i]);
                Grid.SetRow(element, nextRow + i / 3);
                Grid.SetColumn(element, i % 3);
                if (pending.Count == 1) Grid.SetColumnSpan(element, 3);
                CompactGrid.Children.Add(element);
            }
        }

        AttentionHeader.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AttentionBox.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        AutomationProperties.SetName(AttentionList, L10n.T("status.group.attention"));
        AutomationProperties.SetName(CompactGrid, L10n.T("status.group.pending"));
    }

    private FrameworkElement CompactItem(StatusRowData item)
    {
        var root = new Grid { Margin = new Thickness(0, 0, 14, 4) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = CompactIcon(item.Status);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 1, 0, 0);
        root.Children.Add(icon);

        var text = new WrapPanel();
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        text.Children.Add(title);

        var detail = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0),
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "BodyDimBrush");
        var original = item.Summary?.Trim() ?? "";
        var summary = original;
        var word = L10n.T(item.Status switch
        {
            "pass" => "status.pass",
            "skipped" => "status.skipped",
            _ => "status.info",
        });
        var includesStatus = original.StartsWith(word, StringComparison.OrdinalIgnoreCase)
            && (original.Length == word.Length || char.IsWhiteSpace(original[word.Length])
                || original[word.Length] is ',' or ';' or ':' or '-' or '–' or '—' or '.');
        if (item.Status == "pass")
        {
            // O visto já diz que está bom: fica só o que acrescenta algo.
            if (includesStatus)
                summary = original[word.Length..].TrimStart(' ', '\t', '\r', '\n', ',', ';', ':', '-', '–', '—', '.');
            if (summary.Length > 0) detail.Inlines.Add(new Run(summary));
        }
        else if (item.Status == "skipped")
        {
            if (includesStatus)
                summary = original[word.Length..].TrimStart(' ', '\t', '\r', '\n', ',', ';', ':', '-', '–', '—', '.');
            var summaryAlreadySaysPending = (summary.StartsWith(L10n.T("state.item.screentest.summary"), StringComparison.OrdinalIgnoreCase)
                    || summary.StartsWith(L10n.T("ux.pendingTest"), StringComparison.OrdinalIgnoreCase));
            if (!summaryAlreadySaysPending)
            {
                var label = new Run(word) { FontWeight = FontWeights.SemiBold };
                label.SetResourceReference(Run.ForegroundProperty, "DimBrush");
                detail.Inlines.Add(label);
                if (summary.Length > 0) detail.Inlines.Add(new Run(", " + summary));
            }
            else if (summary.Length > 0) detail.Inlines.Add(new Run(summary));
        }
        else if (summary.Length > 0)
            detail.Inlines.Add(new Run(summary));
        if (item.ShowTestAction)
        {
            detail.Inlines.Add(new Run("  "));
            var run = new Run(L10n.T("status.testnow"));
            run.SetResourceReference(Run.ForegroundProperty, "AccentTextBrush");
            var link = new Hyperlink(run);
            link.Click += (_, _) => TestRequested?.Invoke(this, item);
            detail.Inlines.Add(link);
        }
        text.Children.Add(detail);
        Fit(text);

        Grid.SetColumn(text, 1);
        root.Children.Add(text);
        // Preservar a leitura original, sem anunciar o estado duas vezes.
        var spoken = includesStatus ? original : original.Length == 0 ? word : $"{word}. {original}";
        AutomationProperties.SetName(root, $"{item.Title}: {spoken}");
        return root;
    }

    private static FrameworkElement CompactIcon(string status) => status == "pass"
        ? StatusRow.StatusIcon("IconPass", "SuccessTextBrush")
        : StatusRow.StatusIcon("IconSkip", "DimBrush");
}
