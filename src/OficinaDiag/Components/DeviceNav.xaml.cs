using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace OficinaDiag.Components;

/// <summary>Faixa do aparelho e secções: Diagnóstico, Reparar, Instalar e Entregar.</summary>
public partial class DeviceNav : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty DeviceNameProperty =
        DependencyProperty.Register(nameof(DeviceName), typeof(string), typeof(DeviceNav),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty DeviceStatusProperty =
        DependencyProperty.Register(nameof(DeviceStatus), typeof(string), typeof(DeviceNav),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty CurrentTabProperty =
        DependencyProperty.Register(nameof(CurrentTab), typeof(string), typeof(DeviceNav),
            new PropertyMetadata("estado", OnContentChanged));

    public static readonly DependencyProperty DeviceReadingProperty =
        DependencyProperty.Register(nameof(DeviceReading), typeof(string), typeof(DeviceNav),
            new PropertyMetadata("", OnContentChanged));

    public DeviceNav()
    {
        InitializeComponent();
        SizeChanged += (_, _) => FitWidth();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateContent;
            L10n.Changed += UpdateContent;
            UpdateContent();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateContent;
    }

    public event EventHandler<string>? TabRequested;

    private static readonly Geometry ReportIcon = Geometry.Parse(
        "M8,6 H17 L23,12 V26 H8 Z M17,6 V12 H23 M11.5,16 H19.5 M11.5,20 H17");

    internal void SetIdentity(string suffix, bool report, bool live)
    {
        _phoneIcon ??= IdentityPath.Data;
        IdentityPath.Data = report && !live ? ReportIcon : _phoneIcon;
        LinkDot.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        LinkDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "PassBrush");
        DeviceStatusText.SetResourceReference(TextBlock.ForegroundProperty, live ? "SuccessTextBrush" : "BodyDimBrush");
        DeviceSuffix.Text = suffix;
        DeviceSuffix.Visibility = suffix.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(IdentityPanel, L10n.T(report && !live ? "connection.report" : "connection.active"));
    }

    private Geometry? _phoneIcon;

    public string DeviceName
    {
        get => (string)GetValue(DeviceNameProperty);
        set => SetValue(DeviceNameProperty, value);
    }

    public string DeviceStatus
    {
        get => (string)GetValue(DeviceStatusProperty);
        set => SetValue(DeviceStatusProperty, value);
    }

    /// <summary>Carga e temperatura lidas no diagnóstico; só aparece quando sobra espaço.</summary>
    public string DeviceReading
    {
        get => (string)GetValue(DeviceReadingProperty);
        set => SetValue(DeviceReadingProperty, value);
    }

    private void FitWidth()
    {
        DeviceReadingText.Visibility = ActualWidth >= 1000 ? Visibility.Visible : Visibility.Collapsed;
        var padding = ActualWidth > 0 && ActualWidth < 780 ? new Thickness(9, 9, 9, 9) : new Thickness(12, 9, 12, 9);
        foreach (var tab in new[] { EstadoButton, ResolverButton, InstalarButton, EntregarButton, BancadaButton })
            tab.Padding = padding;
        IdentityPanel.MaxWidth = ActualWidth is > 0 and < 780 ? 174 : 272;
        IdentityIcon.Visibility = ActualWidth is > 0 and < 780 ? Visibility.Collapsed : Visibility.Visible;
    }

    public string CurrentTab
    {
        get => (string)GetValue(CurrentTabProperty);
        set => SetValue(CurrentTabProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DeviceNav)d).UpdateContent();

    private bool _personal;
    private bool _technician;

    public void SetPersonal(bool personal)
    {
        if (_personal == personal) return;
        _personal = personal;
        UpdateContent();
    }

    public void SetTechnician(bool technician)
    {
        if (_technician == technician) return;
        _technician = technician;
        UpdateContent();
    }

    private void UpdateContent()
    {
        DeviceNameText.Text = DeviceName;
        IdentityPanel.Visibility = string.IsNullOrEmpty(DeviceName) && string.IsNullOrEmpty(DeviceStatus)
            ? Visibility.Collapsed : Visibility.Visible;
        DeviceStatusText.Text = DeviceStatus;
        DeviceStatusText.Visibility = string.IsNullOrEmpty(DeviceStatus) ? Visibility.Collapsed : Visibility.Visible;
        DeviceReadingText.Text = DeviceReading;
        EstadoButton.Content = L10n.T("nav.estado");
        ResolverButton.Content = L10n.T("nav.resolver");
        InstalarButton.Content = L10n.T("nav.instalar");
        var reportTab = L10n.T(_personal ? "ux.personal.report" : "nav.entregar");
        EntregarButton.Content = reportTab;
        var bancadaTab = L10n.T("nav.bancada");
        BancadaButton.Content = bancadaTab;
        var showBancada = _technician || CurrentTab == "bancada";
        BancadaSeparator.Visibility = showBancada ? Visibility.Visible : Visibility.Collapsed;
        BancadaButton.Visibility = showBancada ? Visibility.Visible : Visibility.Collapsed;
        PaintTab(EstadoButton, CurrentTab == "estado");
        PaintTab(ResolverButton, CurrentTab == "resolver");
        PaintTab(InstalarButton, CurrentTab == "instalar");
        PaintTab(EntregarButton, CurrentTab == "entregar");
        PaintTab(BancadaButton, CurrentTab == "bancada");
        AutomationProperties.SetName(EstadoButton, L10n.T("nav.estado"));
        AutomationProperties.SetName(ResolverButton, L10n.T("nav.resolver"));
        AutomationProperties.SetName(InstalarButton, L10n.T("nav.instalar"));
        AutomationProperties.SetName(EntregarButton, reportTab);
        AutomationProperties.SetName(BancadaButton, bancadaTab);
    }

    private void PaintTab(System.Windows.Controls.Button button, bool active)
    {
        button.SetResourceReference(Control.ForegroundProperty, active ? "FgBrush" : "DimBrush");
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        if (active) button.SetResourceReference(Control.BorderBrushProperty, "AccentTextBrush");
        else button.BorderBrush = Brushes.Transparent;
    }

    private void Estado_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "estado");
    private void Resolver_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "resolver");
    private void Instalar_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "instalar");
    private void Entregar_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "entregar");
    private void Bancada_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "bancada");
}
