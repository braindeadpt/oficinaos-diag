using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace OficinaDiag.Components;

/// <summary>
/// Cabo USB-C por baixo do telemóvel. Sem telemóvel ligado, a ficha espera
/// abaixo da porta com a ponta à vista; ligado, fica encaixada. O fio ocupa a
/// altura que tiver e sai pelo fundo, em direção ao PC: nunca acaba no ar.
/// </summary>
public partial class UsbCable : UserControl
{
    private const double UnpluggedGap = 27;
    private const double PluggedGap = 0.8;
    private const double CordStart = 69;
    private const double MaxSway = 46;
    private const int LightCount = 6;
    private const double LightSize = 6.4;
    private static readonly TimeSpan LightTravel = TimeSpan.FromSeconds(1.5);

    private bool _connected;
    private bool _reading;
    private double _scale = 1;
    private PathGeometry? _cord;

    public UsbCable()
    {
        InitializeComponent();
        PlugOffset.Y = UnpluggedGap;
        for (var i = 0; i < LightCount; i++)
        {
            var light = new Ellipse { Width = LightSize, Height = LightSize, RenderTransform = new TranslateTransform() };
            light.SetResourceReference(Shape.FillProperty, "CableLightBrush");
            Canvas.SetLeft(light, -LightSize / 2);
            Canvas.SetTop(light, -LightSize / 2);
            Lights.Children.Add(light);
        }
        SizeChanged += (_, _) => DrawCord();
        IsVisibleChanged += (_, _) => UpdateLights();
    }

    /// <summary>Põe a ficha na porta do telemóvel desenhado no mesmo ecrã.</summary>
    public void AlignTo(PhoneMap phone)
    {
        if (phone.ActualWidth <= 0 || !phone.IsVisible || !IsVisible) return;
        var toCable = phone.TransformToVisual(this);
        Align(toCable.Transform(new Point(1, 0)).X - toCable.Transform(new Point(0, 0)).X, toCable.Transform(phone.PortPosition).X);
    }

    /// <summary>Escala e centro da porta, medidos no desenho do telemóvel.</summary>
    public void Align(double scale, double portX)
    {
        if (scale <= 0) return;
        _scale = scale;
        DrawingScale.ScaleX = DrawingScale.ScaleY = scale;
        DrawingOrigin.X = portX;
        DrawCord();
    }

    public void SetConnected(bool connected)
    {
        if (connected == _connected) return;
        _connected = connected;
        var target = connected ? PluggedGap : UnpluggedGap;
        var from = PlugOffset.Y;
        PlugOffset.BeginAnimation(TranslateTransform.YProperty, null);
        PlugOffset.Y = target;
        DrawCord();
        // Só o gesto de encaixar se anima, uma vez, e só com movimento ligado no Windows.
        if (connected && Motion.Allowed(this))
            Motion.Play(PlugOffset, TranslateTransform.YProperty, from, target, PlugMilliseconds, ease: Motion.InOut);
    }

    /// <summary>Tempo que a ficha leva a entrar; o telemóvel só reage depois.</summary>
    internal const double PlugMilliseconds = 300;

    /// <summary>A luz só corre enquanto chegam dados: se a leitura parar, ela também para.</summary>
    public void SetReading(bool reading)
    {
        if (reading == _reading) return;
        _reading = reading;
        UpdateLights();
    }

    private void UpdateLights()
    {
        var run = _reading && _cord is not null && Motion.Allowed(this);
        Lights.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < Lights.Children.Count; i++)
        {
            var offset = (TranslateTransform)Lights.Children[i].RenderTransform;
            Motion.Stop(offset, TranslateTransform.XProperty);
            Motion.Stop(offset, TranslateTransform.YProperty);
            if (!run) continue;
            // Começo no passado: as luzes já aparecem espalhadas pelo fio.
            var begin = -LightTravel * i / LightCount;
            foreach (var (property, source) in new[]
                     {
                         (TranslateTransform.XProperty, PathAnimationSource.X),
                         (TranslateTransform.YProperty, PathAnimationSource.Y),
                     })
                Motion.Loop(offset, property, new DoubleAnimationUsingPath
                {
                    PathGeometry = _cord, Source = source, Duration = LightTravel, BeginTime = begin,
                });
        }
    }

    private void DrawCord()
    {
        // O fio começa dentro da proteção, por isso o encaixe não abre uma falha.
        var top = CordStart - 14 + (_connected ? PluggedGap : UnpluggedGap);
        var bottom = Math.Max(top + 20, ActualHeight / _scale + 12);
        var length = bottom - top;
        var sway = Math.Min(MaxSway, Math.Max(0, length - 60) * 0.22);
        var cord = new StreamGeometry();
        using (var draw = cord.Open())
        {
            draw.BeginFigure(new Point(0, top), false, false);
            draw.LineTo(new Point(0, top + 14), true, true);
            draw.BezierTo(new Point(0, top + length * 0.5), new Point(-sway, top + length * 0.5),
                new Point(-sway, bottom), true, true);
        }
        cord.Freeze();
        CordEdge.Data = CordBody.Data = CordShine.Data = cord;
        _cord = PathGeometry.CreateFromGeometry(cord);
        _cord.Freeze();
        UpdateLights();
    }
}
