using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>
/// Desenha as medições de uma área: uma barra dividida (por exemplo espaço
/// usado e livre) ou uma barra por linha (por exemplo temperaturas). Os
/// valores estão sempre escritos ao lado: a barra só ajuda a comparar.
/// </summary>
public sealed class AreaChartView : StackPanel
{
    public void SetChart(AreaChart? chart)
    {
        Children.Clear();
        Visibility = chart is { Parts.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (chart is null || chart.Parts.Count == 0) return;
        if (chart.Kind == "stack") AddStack(chart.Parts);
        else AddBars(chart.Parts);
        AutomationProperties.SetName(this,
            string.Join(", ", chart.Parts.Select(p => $"{p.Label}: {p.Value}")));
    }

    /// <summary>Uma linha: o nome, o valor que mais importa e a barra. O resto está na página da área.</summary>
    public void SetBrief(string title, AreaChart chart)
    {
        Children.Clear();
        var main = chart.Kind == "stack" ? chart.Parts[0] : chart.Parts.MaxBy(p => p.Share)!;
        if (chart.Kind == "stack")
        {
            AddStack(chart.Parts);
            Children.RemoveAt(1);
            ((FrameworkElement)Children[0]).Height = 8;
        }
        else AddBars([main]);
        if (Children[0] is Grid { RowDefinitions.Count: > 0 } row)
        {
            row.Children.RemoveAt(0);
            row.Margin = default;
            ((FrameworkElement)row.Children[0]).Margin = default;
        }
        var caption = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var value = Text(main.Value, "FgBrush", new Thickness(8, 0, 0, 0), true);
        DockPanel.SetDock(value, Dock.Right);
        caption.Children.Add(value);
        // Um nome comprido encolhe em vez de se partir a meio da palavra.
        var name = Text(title, "FgBrush", default, true);
        name.TextWrapping = TextWrapping.NoWrap;
        caption.Children.Add(new Viewbox
        {
            Child = name,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        Children.Insert(0, caption);
        AutomationProperties.SetName(this, string.Join(", ", chart.Parts.Select(p => $"{p.Label}: {p.Value}")));
    }

    private void AddStack(IReadOnlyList<AreaChartPart> parts)
    {
        var bar = new Grid { Height = 14 };
        for (var i = 0; i < parts.Count; i++)
        {
            var share = Math.Clamp(parts[i].Share, 0, 1);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            if (share <= 0) continue;
            var piece = new Border
            {
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                BorderThickness = new Thickness(1),
            };
            Paint(piece, parts[i].Tone);
            Grid.SetColumn(piece, i);
            bar.Children.Add(piece);
        }
        Children.Add(bar);

        var legend = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var part in parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 2) };
            var swatch = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Paint(swatch, part.Tone);
            row.Children.Add(swatch);
            row.Children.Add(Text(part.Label + " ", "BodyDimBrush", new Thickness(7, 0, 0, 0)));
            row.Children.Add(Text(part.Value, "FgBrush", new Thickness(2, 0, 0, 0), true));
            legend.Children.Add(row);
        }
        Children.Add(legend);
    }

    private void AddBars(IReadOnlyList<AreaChartPart> parts)
    {
        foreach (var part in parts)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = new DockPanel();
            var value = Text(part.Value, "FgBrush", new Thickness(8, 0, 0, 0), true);
            DockPanel.SetDock(value, Dock.Right);
            caption.Children.Add(value);
            caption.Children.Add(Text(part.Label, "BodyDimBrush", default));
            row.Children.Add(caption);

            var share = Math.Clamp(part.Share, 0, 1);
            var track = new Border { Height = 8, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 4, 0, 0) };
            track.SetResourceReference(Border.BackgroundProperty, "SubtleBrush");
            var fill = new Grid();
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
            var piece = new Border { CornerRadius = new CornerRadius(3) };
            Paint(piece, part.Tone);
            fill.Children.Add(piece);
            track.Child = fill;
            Grid.SetRow(track, 1);
            row.Children.Add(track);
            Children.Add(row);
        }
    }

    private static TextBlock Text(string text, string brush, Thickness margin, bool strong = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 13,
            Margin = margin,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static void Paint(Border target, string tone)
    {
        var brush = tone switch
        {
            "ok" => "PassBrush",
            "dark" => "BodyDimBrush",
            "soft" => "FaintBrush",
            "warn" => "WarnBrush",
            "empty" => "SubtleBrush",
            _ => "AccentTextBrush",
        };
        target.SetResourceReference(Border.BackgroundProperty, brush);
        // A parte vazia precisa de contorno para se distinguir do fundo.
        target.SetResourceReference(Border.BorderBrushProperty, tone == "empty" ? "FaintBrush" : brush);
    }
}
