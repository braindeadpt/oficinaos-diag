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
        OkHeader.Text = L10n.T("status.group.ok");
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
                Text = L10n.T(group.Key), FontSize = 15, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, nextRow == 0 && attention.Count == 0 ? 0 : 16, 0, 7)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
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
        OkHeader.Visibility = Visibility.Collapsed;
        OkHeader.Margin = new Thickness(0, attention.Count > 0 ? 15 : 0, 0, 7);

        AutomationProperties.SetName(AttentionList, L10n.T("status.group.attention"));
        AutomationProperties.SetName(CompactGrid, L10n.T("status.group.ok"));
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
        // Nas maquetas o que está bem não leva rótulo de veredicto — o visto
        // verde já o diz. Só o «Não testado» aparece, porque é a parte que
        // pede ação; e se o resumo começar pela mesma palavra, não se repete.
        var summary = item.Summary?.Trim() ?? "";
        if (item.Status == "skipped")
        {
            var labelText = L10n.T("status.skipped");
            if (summary.StartsWith(labelText, StringComparison.OrdinalIgnoreCase))
                summary = summary[labelText.Length..].TrimStart(' ', ',', ';', '-', '–');
            var label = new Run(labelText);
            label.SetResourceReference(Run.ForegroundProperty, "DimBrush");
            detail.Inlines.Add(label);
            if (summary.Length > 0) detail.Inlines.Add(new Run(", " + summary));
        }
        else if (summary.Length > 0)
        {
            detail.Inlines.Add(new Run(char.ToUpperInvariant(summary[0]) + summary[1..]));
        }
        if (item.ShowTestAction)
        {
            detail.Inlines.Add(new Run(" — "));
            var run = new Run(L10n.T("status.testnow"));
            run.SetResourceReference(Run.ForegroundProperty, "AccentTextBrush");
            var link = new Hyperlink(run);
            link.Click += (_, _) => TestRequested?.Invoke(this, item);
            detail.Inlines.Add(link);
        }
        text.Children.Add(detail);

        Grid.SetColumn(text, 1);
        root.Children.Add(text);
        var estadoA11y = item.Status switch
        {
            "pass" => L10n.T("status.pass"),
            "skipped" => L10n.T("status.skipped"),
            _ => L10n.T("status.info"),
        };
        AutomationProperties.SetName(root, $"{item.Title}: {estadoA11y}. {item.Summary}");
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
