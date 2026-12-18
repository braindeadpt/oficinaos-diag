using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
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
        Loaded += (_, _) =>
        {
            L10n.Changed -= Render;
            L10n.Changed += Render;
            Render();
        };
        Unloaded += (_, _) => L10n.Changed -= Render;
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
            Canvas.SetTop(marker, y - 18 + ordinal * 28);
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
        var grid = new Grid { Width = 36, Height = 36 };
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
