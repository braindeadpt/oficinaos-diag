using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OficinaDiag.Components;

/// <summary>
/// Sinal de estado desenhado (visto, cruz, triângulo, círculo tracejado).
/// É decorativo: quem o usa tem de dar o estado também em texto ou no nome
/// acessível, porque a cor e a forma não chegam a todos.
/// </summary>
public sealed class StatusGlyph : Viewbox
{
    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(nameof(Status), typeof(string), typeof(StatusGlyph),
            new PropertyMetadata("info", (d, _) => ((StatusGlyph)d).Render()));

    public StatusGlyph()
    {
        Width = 16;
        Height = 16;
        Stretch = Stretch.Uniform;
        Focusable = false;
        Render();
    }

    public string Status
    {
        get => (string)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    private void Render()
    {
        var canvas = new Canvas { Width = 16, Height = 16 };
        var (icon, brush) = Status switch
        {
            "pass" => ("IconPass", "PassBrush"),
            "fail" => ("IconFail", "FailBrush"),
            "warn" => ("IconWarn", "WarnBrush"),
            "skipped" => ("IconSkip", "DimBrush"),
            _ => ("", "DimBrush"),
        };
        if (icon.Length == 0)
        {
            var dot = new Ellipse { Width = 5, Height = 5 };
            dot.SetResourceReference(Shape.FillProperty, brush);
            Canvas.SetLeft(dot, 5.5);
            Canvas.SetTop(dot, 5.5);
            canvas.Children.Add(dot);
        }
        else
        {
            var path = new Path
            {
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            if (Status == "skipped")
            {
                path.StrokeThickness = 1.4;
                path.StrokeDashArray = [1.4, 1.6];
                path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Flat;
            }
            path.SetResourceReference(Path.DataProperty, icon);
            path.SetResourceReference(Shape.StrokeProperty, brush);
            canvas.Children.Add(path);
        }
        Child = canvas;
    }
}
