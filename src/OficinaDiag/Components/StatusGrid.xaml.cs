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
            Render();
        };
        Unloaded += (_, _) => L10n.Changed -= Render;
    }

    public event EventHandler<StatusRowData>? TestRequested;

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusGrid)d).Render();

    private void Render()
    {
        AttentionHeader.Text = L10n.T("status.group.attention");
        AttentionList.Children.Clear();
        CompactGrid.Children.Clear();
        CompactGrid.RowDefinitions.Clear();

        var items = ItemsSource?.Cast<StatusRowData>().ToList() ?? [];
        var attention = items.Where(i => i.Status is "warn" or "fail").ToList();
        var groups = new[]
        {
            (Key: "status.group.pending", Items: items.Where(i => i.Status == "skipped").ToList()),
            (Key: "status.group.tested", Items: items.Where(i => i.Status == "pass").ToList()),
            (Key: "status.group.measurements", Items: items.Where(i =>
                i.Status is not ("warn" or "fail" or "skipped" or "pass")).ToList()),
        };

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
                MarkerNumber = item.MarkerNumber,
                OuterBorder = false,
                IsExpanded = i == 0 && !string.IsNullOrWhiteSpace(item.Detail),
            };
            row.TestRequested += (_, _) => TestRequested?.Invoke(this, item);
            AttentionList.Children.Add(row);
        }

        var nextRow = 0;
        foreach (var group in groups.Where(g => g.Items.Count > 0))
        {
            CompactGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var header = new TextBlock
            {
                Text = L10n.T(group.Key),
                Style = (Style)FindResource("DiagSectionTitle"),
                Margin = new Thickness(0, nextRow == 0 && attention.Count == 0 ? 0 : 16, 0, 8)
            };
            Grid.SetRow(header, nextRow++);
            Grid.SetColumnSpan(header, 3);
            CompactGrid.Children.Add(header);
            for (var i = 0; i < group.Items.Count; i++)
            {
                if (i % 3 == 0)
                    CompactGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var element = CompactItem(group.Items[i]);
                Grid.SetRow(element, nextRow + i / 3);
                Grid.SetColumn(element, i % 3);
                CompactGrid.Children.Add(element);
            }
            nextRow += (group.Items.Count + 2) / 3;
        }

        AttentionHeader.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AttentionBox.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        AutomationProperties.SetName(AttentionList, L10n.T("status.group.attention"));
        AutomationProperties.SetName(CompactGrid,
            string.Join(", ", groups.Where(g => g.Items.Count > 0).Select(g => L10n.T(g.Key))));
    }

    private FrameworkElement CompactItem(StatusRowData item)
    {
        var root = new Grid { Margin = new Thickness(0, 0, 18, 11) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = CompactIcon(item.Status);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 1, 0, 0);
        root.Children.Add(icon);

        var text = new StackPanel();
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
        if (item.Status is "skipped" or "pass")
        {
            if (includesStatus)
                summary = original[word.Length..].TrimStart(' ', '\t', '\r', '\n', ',', ';', ':', '-', '–', '—', '.');
            var summaryAlreadySaysPending = item.Status == "skipped"
                && (summary.StartsWith(L10n.T("state.item.screentest.summary"), StringComparison.OrdinalIgnoreCase)
                    || summary.StartsWith(L10n.T("ux.pendingTest"), StringComparison.OrdinalIgnoreCase));
            if (!summaryAlreadySaysPending)
            {
                var label = new Run(word) { FontWeight = FontWeights.SemiBold };
                label.SetResourceReference(Run.ForegroundProperty, item.Status == "pass" ? "SuccessTextBrush" : "DimBrush");
                detail.Inlines.Add(label);
                if (summary.Length > 0) detail.Inlines.Add(new Run(", " + summary));
            }
            else if (summary.Length > 0) detail.Inlines.Add(new Run(summary));
        }
        else if (summary.Length > 0)
            detail.Inlines.Add(new Run(summary));
        if (item.ShowTestAction)
        {
            detail.Inlines.Add(new LineBreak());
            var run = new Run(L10n.T("status.testnow"));
            run.SetResourceReference(Run.ForegroundProperty, "AccentTextBrush");
            var link = new Hyperlink(run);
            link.Click += (_, _) => TestRequested?.Invoke(this, item);
            detail.Inlines.Add(link);
        }
        text.Children.Add(detail);

        Grid.SetColumn(text, 1);
        root.Children.Add(text);
        // Preservar a leitura original, sem anunciar o estado duas vezes.
        var spoken = includesStatus ? original : original.Length == 0 ? word : $"{word}. {original}";
        AutomationProperties.SetName(root, $"{item.Title}: {spoken}");
        return root;
    }

    private FrameworkElement CompactIcon(string status)
    {
        if (status == "pass")
        {
            var check = new Path
            {
                Data = Geometry.Parse("M 4.2,8.4 L 7,11.2 L 12,4.8"),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            check.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
            var circle = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Child = check,
            };
            circle.SetResourceReference(Border.BackgroundProperty, "PassBrush");
            return circle;
        }

        var dotted = new Grid { Width = 17, Height = 17 };
        var ellipse = new Ellipse
        {
            StrokeThickness = 1.3,
            StrokeDashArray = new DoubleCollection { 1.4, 1.4 },
        };
        ellipse.SetResourceReference(Shape.StrokeProperty, "DimBrush");
        dotted.Children.Add(ellipse);
        return dotted;
    }
}
