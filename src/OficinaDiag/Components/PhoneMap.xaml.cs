using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using OficinaDiag.Presentation;
using OficinaDiag.Zones;

namespace OficinaDiag.Components;

/// <summary>Marcador numerado de um problema; X/Y são posições normalizadas opcionais (0–1) dentro da silhueta.</summary>
public sealed record PhoneMapMarker(DeviceZone Zone, int Number, string Label, double? X = null, double? Y = null)
{
    /// <summary>A nova medição confirmou a reparação: mostra um visto em vez do número.</summary>
    public bool Repaired { get; init; }
}

/// <summary>
/// Silhueta vetorial do telemóvel com marcadores numerados por zona.
/// As geometrias moram em Assets/Devices; o controlo só escolhe a família,
/// aplica os tokens do tema e posiciona os marcadores.
/// </summary>
public partial class PhoneMap : UserControl
{
    private const double PhoneWidth = 220.0;
    private const double PhoneHeight = 440.0;

    public static readonly DependencyProperty DeviceFamilyProperty =
        DependencyProperty.Register(nameof(DeviceFamily), typeof(string), typeof(PhoneMap),
            new PropertyMetadata("holepunch", OnVisualChanged));

    public static readonly DependencyProperty ShowBackProperty =
        DependencyProperty.Register(nameof(ShowBack), typeof(bool), typeof(PhoneMap),
            new PropertyMetadata(false, OnVisualChanged));

    public static readonly DependencyProperty MarkersProperty =
        DependencyProperty.Register(nameof(Markers), typeof(IEnumerable), typeof(PhoneMap),
            new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(nameof(ShowLegend), typeof(bool), typeof(PhoneMap),
            new PropertyMetadata(true, OnVisualChanged));

    public PhoneMap()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => UpdateLoops();
        Loaded += (_, _) =>
        {
            L10n.Changed -= Render;
            L10n.Changed += Render;
            // Voltar a desenhar sem motivo apagava a animação que estivesse a correr.
            if (_language != L10n.Current) Render();
        };
        Unloaded += (_, _) => L10n.Changed -= Render;
    }

    /// <summary>Centro da porta na aresta inferior, em coordenadas deste controlo.</summary>
    public Point PortPosition => MapHost.TranslatePoint(new Point(PhoneWidth / 2, PhoneHeight), this);

    private bool _reading;
    private bool _receiving;
    private bool _connected = true;
    private double? _level;

    public void ShowProgress(int completed, int total)
    {
        Readout.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = Visibility.Visible;
        DisplayValue.Text = $"{completed} / {total}";
        DisplayCaption.Text = L10n.T("ux.coverage");
        MeterScale.ScaleX = total > 0 ? Math.Clamp((double)completed / total, 0, 1) : 0;
    }

    /// <param name="connected">Sem telemóvel ligado, o ecrã do desenho fica apagado.</param>
    /// <param name="receiving">Chegam dados: as ondas mexem. Se a leitura parar, elas param.</param>
    public void ShowConnection(bool connected, bool reading, bool receiving, string label, double? percent = null)
    {
        var woke = connected && !_connected;
        _connected = connected;
        Sleep.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        Glass.Opacity = connected ? 1 : 0.35;
        Readout.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = reading && percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
        MeterScale.ScaleX = Math.Clamp(percent.GetValueOrDefault() / 100, 0, 1);
        DisplayValue.Text = !reading ? "USB" : percent is { } value ? $"{value:0} %" : L10n.T("ux.analyse");
        DisplayCaption.Text = label;
        if (woke) PlayWake();
        else if (!connected) StopWake();

        var changed = reading != _reading || receiving != _receiving;
        _reading = reading;
        _receiving = receiving;
        changed |= SetLevel(reading ? percent ?? _level : null);
        if (changed) UpdateLoops();
    }

    private int _wake;

    /// <summary>O pulso sem animação: lido a meio de uma, o destino ficava errado.</summary>
    private double PulseOpacity => (double)Pulse.GetAnimationBaseValue(OpacityProperty);

    /// <summary>O cabo saiu a meio: o ecrã apaga-se logo, sem acabar de acordar.</summary>
    private void StopWake()
    {
        _wake++;
        Motion.Stop(Nudge, TranslateTransform.YProperty);
        foreach (var part in new UIElement[] { Sleep, Glass, Pulse, Readout }) Motion.Stop(part, OpacityProperty);
        Motion.Stop(Pulse, Shape.StrokeDashOffsetProperty);
    }

    /// <summary>A ficha entra, o telemóvel cede um nada e o ecrã acorda.</summary>
    private void PlayWake()
    {
        if (!Motion.Allowed(this)) return;
        const double plugged = UsbCable.PlugMilliseconds;
        var nudge = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        nudge.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(plugged - 60))));
        nudge.KeyFrames.Add(new EasingDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(plugged + 20)), Motion.Out));
        nudge.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(plugged + 280)), Motion.InOut));
        Nudge.BeginAnimation(TranslateTransform.YProperty, nudge);

        var wake = ++_wake;
        Sleep.Visibility = Visibility.Visible;
        Motion.Play(Sleep, OpacityProperty, 1, 0, 420, plugged, done: () =>
        {
            // Se entretanto o cabo saiu, mesmo que já tenha voltado, manda a ligação mais recente.
            if (wake == _wake) Sleep.Visibility = Visibility.Collapsed;
        });
        Motion.Play(Glass, OpacityProperty, 0.35, 1, 420, plugged);
        Motion.Play(Pulse, Shape.StrokeDashOffsetProperty, 84, 0, 700, plugged + 180, Motion.InOut);
        Motion.Play(Pulse, OpacityProperty, 0, PulseOpacity, 80, plugged + 180);
        Motion.Play(Readout, OpacityProperty, 0, 1, 300, plugged + 240);
    }

    /// <summary>Altura das ondas; null volta ao desenho parado. Devolve se mudou de modo.</summary>
    private bool SetLevel(double? percent)
    {
        static double Height(double value) => 395 - 3.35 * Math.Clamp(value, 0, 100);
        if (percent == _level) return false;
        var before = _level;
        _level = percent;
        LevelWaves.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
        RestWaves.Visibility = percent is null ? Visibility.Visible : Visibility.Collapsed;
        if (percent is { } now)
        {
            // Parte de onde a onda se vê agora; o destino é calculado, porque Level.Y ainda
            // devolve o valor em movimento quando chegam duas percentagens seguidas.
            var from = Level.Y;
            var to = Height(now);
            Level.Y = to;
            if (Motion.Allowed(this))
                Motion.Play(Level, TranslateTransform.YProperty, before is null ? Height(0) : from, to, 650, ease: Motion.InOut);
        }
        return before is null != percent is null;
    }

    private void UpdateLoops()
    {
        Motion.Stop(Sweep, TranslateTransform.YProperty);
        Motion.Stop(WaveBack, TranslateTransform.XProperty);
        Motion.Stop(WaveFront, TranslateTransform.XProperty);
        var run = _receiving && Motion.Allowed(this);
        // Sem percentagem medida, uma linha a varrer: não se inventa um nível.
        ScanLine.Visibility = run && _level is null ? Visibility.Visible : Visibility.Collapsed;
        if (!run) return;
        if (_level is null)
        {
            Motion.Loop(Sweep, TranslateTransform.YProperty, new DoubleAnimation(112, 343, TimeSpan.FromSeconds(1.2))
            {
                AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            return;
        }
        Motion.Loop(WaveBack, TranslateTransform.XProperty, new DoubleAnimation(0, -220, TimeSpan.FromSeconds(5)));
        Motion.Loop(WaveFront, TranslateTransform.XProperty, new DoubleAnimation(-220, 0, TimeSpan.FromSeconds(7)));
    }

    // ── Raio-X ──────────────────────────────────────────────────────────

    /// <summary>Mostra o interior com os valores medidos; null volta à frente do telemóvel.</summary>
    public void ShowInside(DeviceXRay? xray)
    {
        StopInside();
        InsideDetails.Visibility = xray is null ? Visibility.Collapsed : Visibility.Visible;
        FrontDetails.Opacity = xray is null ? 1 : 0;
        if (xray is null) return;

        CellText.Visibility = ChargeLayer.Visibility = xray.Charge is null ? Visibility.Collapsed : Visibility.Visible;
        CellValue.Text = xray.Charge?.Text ?? "";
        CellCaption.Text = xray.ChargeCaption;
        ChargeLevel.Y = ChargeTop(xray.Charge?.Share ?? 0);
        Heat(xray.ProcessorHeat, ProcessorGlow, ProcessorTag, ProcessorValue);
        Heat(xray.BatteryHeat, BatteryGlow, BatteryTag, BatteryValue);

        var facts = new List<string> { L10n.T("area.xray.name") };
        if (xray.Charge is { } charge) facts.Add($"{L10n.T("area.xray.battery")}: {charge.Text} {xray.ChargeCaption}");
        if (xray.ProcessorHeat is { } hot) facts.Add($"{L10n.T("area.xray.processor")}: {hot.Text}");
        if (xray.BatteryHeat is { } cell) facts.Add($"{L10n.T("area.xray.battery")}: {cell.Text}");
        _insideName = string.Join(". ", facts);
        AutomationProperties.SetName(this, _insideName);
    }

    private string? _insideName;

    private static double ChargeTop(double share) => 360 - 184 * share;

    private static void Heat(XRayPart? part, UIElement glow, UIElement tag, TextBlock value)
    {
        tag.Visibility = part is null ? Visibility.Collapsed : Visibility.Visible;
        glow.Opacity = part?.Share ?? 0;
        value.Text = part?.Text ?? "";
    }

    /// <summary>Uma escolha nova a meio do movimento não herda valores do anterior.</summary>
    private void StopInside()
    {
        foreach (var part in new UIElement[] { FrontDetails, InsideDetails, ProcessorGlow, BatteryGlow })
            Motion.Stop(part, OpacityProperty);
        Motion.Stop(ChargeLevel, TranslateTransform.YProperty);
    }

    /// <summary>O vidro fica transparente e a carga ou o calor chegam ao valor medido.</summary>
    public void PlayInside()
    {
        if (InsideDetails.Visibility != Visibility.Visible || !Motion.Allowed(this)) return;
        StopInside();
        Motion.Play(FrontDetails, OpacityProperty, 1, 0, 420, ease: Motion.InOut);
        Motion.Play(InsideDetails, OpacityProperty, 0, 1, 420, ease: Motion.InOut);
        if (ChargeLayer.Visibility == Visibility.Visible)
            Motion.Play(ChargeLevel, TranslateTransform.YProperty, 366, ChargeLevel.Y, 800, 260, Motion.InOut);
        foreach (var (glow, scale) in new[] { (ProcessorGlow, ProcessorGlowScale), (BatteryGlow, BatteryGlowScale) })
        {
            if (glow.Opacity <= 0) continue;
            Motion.Play(glow, OpacityProperty, 0, glow.Opacity, 800, 260, Motion.InOut);
            Motion.Play(scale, ScaleTransform.ScaleXProperty, 0.35, 1, 800, 260, Motion.InOut);
            Motion.Play(scale, ScaleTransform.ScaleYProperty, 0.35, 1, 800, 260, Motion.InOut);
        }
    }

    // ── Problemas e reparação ───────────────────────────────────────────

    /// <summary>Cada problema acende no seu sítio, no instante pedido para o seu número.</summary>
    public void PlayMarkers(IReadOnlyDictionary<int, double> startByNumber)
    {
        if (!Motion.Allowed(this)) return;
        foreach (var marker in MarkerLayer.Children.OfType<Grid>().ToList())
            if (marker.Tag is PhoneMapMarker item && startByNumber.TryGetValue(item.Number, out var start))
            {
                Motion.Play(marker, OpacityProperty, 0, 1, 90, start);
                Scale(marker, 0.2, 1, 340, start, Motion.Pop);
                Ring(marker, "MarkerBrush", start);
            }
    }

    /// <summary>O problema apaga-se, fica o visto e o pulso volta ao normal.</summary>
    public void PlayRepaired(double start)
    {
        if (!Motion.Allowed(this)) return;
        foreach (var marker in MarkerLayer.Children.OfType<Grid>().ToList())
        {
            if (marker.Tag is not PhoneMapMarker { Repaired: true } item) continue;
            var problem = MakeMarker(item with { Repaired = false });
            AutomationProperties.SetName(problem, "");
            problem.IsHitTestVisible = false;
            Canvas.SetLeft(problem, Canvas.GetLeft(marker));
            Canvas.SetTop(problem, Canvas.GetTop(marker));
            problem.Opacity = 0;
            MarkerLayer.Children.Add(problem);
            Motion.Play(problem, OpacityProperty, 1, 0, 260, start, done: () => MarkerLayer.Children.Remove(problem));
            Motion.Play(marker, OpacityProperty, 0, 1, 90, start + 260);
            Scale(marker, 0.2, 1, 340, start + 260, Motion.Pop);
            Ring(marker, "SuccessTextBrush", start + 260);
        }
        Motion.Play(IrregularPulse, OpacityProperty, PulseOpacity, 0, 420, start, Motion.InOut);
        Motion.Play(Pulse, OpacityProperty, 0, PulseOpacity, 420, start + 200, Motion.InOut);
    }

    private static void Scale(UIElement element, double from, double to, double ms, double delay, IEasingFunction? ease = null)
    {
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        Motion.Play(scale, ScaleTransform.ScaleXProperty, from, to, ms, delay, ease);
        Motion.Play(scale, ScaleTransform.ScaleYProperty, from, to, ms, delay, ease);
    }

    /// <summary>Um anel que abre uma vez à volta do marcador e desaparece.</summary>
    private void Ring(UIElement marker, string brush, double delay)
    {
        var ring = new Ellipse
        {
            Width = 36, Height = 36, StrokeThickness = 2.5, Opacity = 0, IsHitTestVisible = false,
        };
        ring.SetResourceReference(Shape.StrokeProperty, brush);
        Canvas.SetLeft(ring, Canvas.GetLeft(marker));
        Canvas.SetTop(ring, Canvas.GetTop(marker));
        MarkerLayer.Children.Insert(0, ring);
        // Escondido até à sua vez: durante a espera via-se um anel vazio.
        ring.Visibility = Visibility.Hidden;
        var show = new ObjectAnimationUsingKeyFrames();
        show.KeyFrames.Add(new DiscreteObjectKeyFrame(Visibility.Visible, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        ring.BeginAnimation(VisibilityProperty, show);
        Motion.Play(ring, OpacityProperty, 0.8, 0, 720, delay, done: () => MarkerLayer.Children.Remove(ring));
        Scale(ring, 0.8, 2.3, 720, delay);
    }

    public string DeviceFamily
    {
        get => (string)GetValue(DeviceFamilyProperty);
        set => SetValue(DeviceFamilyProperty, value);
    }

    public bool ShowBack
    {
        get => (bool)GetValue(ShowBackProperty);
        set => SetValue(ShowBackProperty, value);
    }

    public IEnumerable? Markers
    {
        get => (IEnumerable?)GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PhoneMap)d).Render();

    private string? _language;

    private void Render()
    {
        if (MarkerLayer is null) return;
        _language = L10n.Current;
        AutomationProperties.SetName(this, _insideName ?? L10n.T("component.phonemap.name"));
        Legend.ItemsSource = Markers;
        Legend.Visibility = ShowLegend ? Visibility.Visible : Visibility.Collapsed;

        var family = DeviceFamily?.ToLowerInvariant() switch
        {
            "notch" => "Notch",
            "iphone" => "IPhone",
            _ => "HolePunch",
        };
        if (TryFindResource(family + "BodyGeometry") is Geometry body)
            BodyPath.Data = body;
        if (TryFindResource(family + "CameraGeometry") is Geometry camera)
            FrontCameraPath.Data = camera;
        var lensKey = family == "HolePunch" ? "HolePunchCameraGlintGeometry" : family + "CameraLensGeometry";
        if (TryFindResource(lensKey) is Geometry lens)
            FrontCameraLensPath.Data = lens;

        FrontDetails.Visibility = ShowBack ? Visibility.Collapsed : Visibility.Visible;
        BackDetails.Visibility = ShowBack ? Visibility.Visible : Visibility.Collapsed;

        MarkerLayer.Children.Clear();
        var byZone = new Dictionary<DeviceZone, int>();
        foreach (var item in Markers?.Cast<PhoneMapMarker>() ?? Enumerable.Empty<PhoneMapMarker>())
        {
            var ordinal = byZone.TryGetValue(item.Zone, out var n) ? n : 0;
            byZone[item.Zone] = ordinal + 1;
            var marker = MakeMarker(item);
            var (zx, zy) = Position(item.Zone);
            var x = item.X is { } nx ? PhoneWidth * Math.Clamp(nx, 0, 1) : zx;
            var y = item.Y is { } ny ? PhoneHeight * Math.Clamp(ny, 0, 1) : zy;
            Canvas.SetLeft(marker, x - 18);
            Canvas.SetTop(marker, Math.Clamp(y - 18 + ordinal * 28, 0, PhoneHeight - 36));
            MarkerLayer.Children.Add(marker);
        }
    }

    private Grid MakeMarker(PhoneMapMarker item)
    {
        var halo = new Border { CornerRadius = new CornerRadius(8), Opacity = 0.22 };
        var color = item.Repaired ? "InsideChargeBrush" : "MarkerBrush";
        halo.SetResourceReference(Border.BackgroundProperty, color);
        var tag = new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(2),
        };
        tag.SetResourceReference(Border.BackgroundProperty, color);
        tag.SetResourceReference(Border.BorderBrushProperty, "PanelBrush");
        var label = new TextBlock
        {
            Text = item.Number.ToString(),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MarkerTextBrush");
        tag.Child = label;
        var name = $"{item.Number}. {item.Label}";
        if (item.Repaired)
        {
            var tick = new Path
            {
                Data = Geometry.Parse("M4,10.5 L8.5,15 L16,5.5"), StrokeThickness = 2.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            tick.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
            tag.Child = tick;
            name = $"{item.Label}: {L10n.T("delivery.marker.fixed")}";
        }
        var grid = new Grid { Width = 36, Height = 36, ToolTip = item.Label, Tag = item };
        grid.Children.Add(halo);
        grid.Children.Add(tag);
        AutomationProperties.SetName(grid, name);
        return grid;
    }

    private static (double X, double Y) Position(DeviceZone zone) =>
        zone switch
        {
            DeviceZone.Screen => (PhoneWidth * 0.52, PhoneHeight * 0.64),
            DeviceZone.Back => (PhoneWidth * 0.50, PhoneHeight * 0.48),
            DeviceZone.Frame => (10, PhoneHeight * 0.48),
            DeviceZone.Cameras => (PhoneWidth * 0.28, PhoneHeight * 0.18),
            DeviceZone.Buttons => (PhoneWidth - 10, PhoneHeight * 0.42),
            DeviceZone.Port => (PhoneWidth * 0.50, PhoneHeight - 10),
            DeviceZone.Sim => (10, PhoneHeight * 0.35),
            DeviceZone.Interior => (PhoneWidth * 0.50, PhoneHeight * 0.38),
            _ => (PhoneWidth * 0.5, PhoneHeight * 0.5),
        };
}
