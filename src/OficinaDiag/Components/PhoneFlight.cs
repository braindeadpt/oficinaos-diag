using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace OficinaDiag.Components;

/// <summary>
/// Leva um desenho de um ecrã para outro por cima de tudo. Dentro da página ficava
/// cortado pela lista ao lado; aqui a janela inteira é o caminho.
/// </summary>
internal sealed class PhoneFlight : Adorner
{
    /// <summary>Os botões laterais saem do contorno do telemóvel.</summary>
    private const double Overflow = 10;

    private readonly VisualBrush _picture;
    private readonly Size _size;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();

    private PhoneFlight(UIElement page, Visual phone, Size size) : base(page)
    {
        IsHitTestVisible = false;
        _size = size;
        _picture = new VisualBrush(phone)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(-Overflow, -Overflow, size.Width + 2 * Overflow, size.Height + 2 * Overflow),
            Stretch = Stretch.Fill,
        };
    }

    /// <summary>
    /// <paramref name="slot"/> fica escondido até o desenho chegar ao seu lugar.
    /// <paramref name="from"/> está em coordenadas de <paramref name="page"/>.
    /// </summary>
    public static bool Start(FrameworkElement page, FrameworkElement slot, Rect from, double milliseconds)
    {
        if (AdornerLayer.GetAdornerLayer(page) is not { } layer
            || VisualTreeHelper.GetChildrenCount(slot) == 0
            || VisualTreeHelper.GetChild(slot, 0) is not Visual phone) return false;
        var to = slot.TransformToVisual(page).TransformBounds(new Rect(slot.RenderSize));
        if (to.Width <= 0) return false;
        var flight = new PhoneFlight(page, phone, to.Size);
        layer.Add(flight);
        slot.Opacity = 0;
        void Land()
        {
            slot.Opacity = 1;
            layer.Remove(flight);
        }
        var size = from.Width / to.Width;
        Motion.Play(flight._scale, ScaleTransform.ScaleXProperty, size, 1, milliseconds, ease: Motion.InOut);
        Motion.Play(flight._scale, ScaleTransform.ScaleYProperty, size, 1, milliseconds, ease: Motion.InOut);
        flight._move.X = to.X;
        flight._move.Y = to.Y;
        Motion.Play(flight._move, TranslateTransform.XProperty, from.X, to.X, milliseconds, ease: Motion.InOut);
        Motion.Play(flight._move, TranslateTransform.YProperty, from.Y, to.Y, milliseconds, ease: Motion.InOut, done: Land);
        return true;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.PushTransform(_move);
        drawingContext.PushTransform(_scale);
        drawingContext.DrawRectangle(_picture, null,
            new Rect(-Overflow, -Overflow, _size.Width + 2 * Overflow, _size.Height + 2 * Overflow));
        drawingContext.Pop();
        drawingContext.Pop();
    }
}
