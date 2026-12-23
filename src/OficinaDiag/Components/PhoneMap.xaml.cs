using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OficinaDiag.Zones;

namespace OficinaDiag.Components;

/// <summary>Marcador numerado de um problema; X/Y são posições normalizadas opcionais (0–1) dentro da silhueta.</summary>
public sealed record PhoneMapMarker(DeviceZone Zone, int Number, string Label, double? X = null, double? Y = null);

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
        IsVisibleChanged += (_, _) => UpdateSweep();
        Loaded += (_, _) =>
        {
            L10n.Changed -= Render;
            L10n.Changed += Render;
            Render();
        };
        Unloaded += (_, _) => L10n.Changed -= Render;
    }

    /// <summary>Centro da porta na aresta inferior, em coordenadas deste controlo.</summary>
    public Point PortPosition => MapHost.TranslatePoint(new Point(PhoneWidth / 2, PhoneHeight), this);

    private bool _reading;

    public void ShowProgress(int completed, int total)
    {
        Readout.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = Visibility.Visible;
        DisplayValue.Text = $"{completed} / {total}";
        DisplayCaption.Text = L10n.T("ux.coverage");
        MeterScale.ScaleX = total > 0 ? Math.Clamp((double)completed / total, 0, 1) : 0;
    }

    public void ShowConnection(bool reading, string label, double? percent = null)
    {
        var changed = reading != _reading;
        _reading = reading;
        Readout.Visibility = Visibility.Visible;
        Meter.Visibility = reading && percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
        MeterScale.ScaleX = Math.Clamp(percent.GetValueOrDefault() / 100, 0, 1);
        DisplayValue.Text = !reading ? "USB" : percent is { } value ? $"{value:0} %" : L10n.T("ux.analyse");
        DisplayCaption.Text = label;
        if (changed) UpdateSweep();
    }

    private void UpdateSweep()
    {
        Sweep.BeginAnimation(TranslateTransform.YProperty, null);
        var animate = IsVisible && _reading && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        ScanLine.Visibility = animate ? Visibility.Visible : Visibility.Collapsed;
        if (animate)
            Sweep.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(112, 343, TimeSpan.FromSeconds(1.2))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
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

    private void Render()
    {
        if (MarkerLayer is null) return;
        AutomationProperties.SetName(this, L10n.T("component.phonemap.name"));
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
        halo.SetResourceReference(Border.BackgroundProperty, "MarkerBrush");
        var tag = new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(2),
        };
        tag.SetResourceReference(Border.BackgroundProperty, "MarkerBrush");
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
        var grid = new Grid { Width = 36, Height = 36, ToolTip = item.Label };
        grid.Children.Add(halo);
        grid.Children.Add(tag);
        AutomationProperties.SetName(grid, $"{item.Number}. {item.Label}");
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
