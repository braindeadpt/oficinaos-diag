using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
        // Dar prioridade ao nome e às ações. A largura disponível também depende
        // da presença da Bancada e das leituras no lado direito.
        var bench = BancadaButton.Visibility == Visibility.Visible;
        var small = ActualWidth < 820;
        var readings = ActualWidth >= 1000 && !string.IsNullOrEmpty(DeviceReading);
        var icons = ActualWidth >= (bench ? 900 : 820)
            && (!readings || ActualWidth >= (bench ? 1120 : 1020));
        DeviceReadingText.Visibility = ActualWidth >= 1000 ? Visibility.Visible : Visibility.Collapsed;
        IdentityPanel.MaxWidth = small ? 174 : 272;
        IdentityIcon.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        var inset = small ? 7 : ActualWidth < 960 ? 10 : 12;
        void SizeTab(Button button, string icon)
        {
            button.Padding = new Thickness(inset, 5, inset, 5);
            button.Tag = icons ? Resources[icon] : null;
        }
        SizeTab(EstadoButton, _hasReport ? "DiagnosisIcon" : "HomeIcon");
        SizeTab(ResolverButton, "RepairIcon");
        SizeTab(InstalarButton, "InstallIcon");
        SizeTab(EntregarButton, _personal ? "SheetIcon" : "DeliveryIcon");
        SizeTab(BancadaButton, "BenchIcon");
    }

    // As setas só deslocam o foco. Enter ou Espaço confirmam a navegação,
    // incluindo a saída de uma inspeção ainda por guardar.
    private void Tabs_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not Button focused
            || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        var tabs = ((Panel)sender).Children.OfType<Button>().Where(b => b.IsVisible && b.IsEnabled).ToList();
        var index = tabs.IndexOf(focused);
        if (index < 0) return;
        var next = e.Key switch
        {
            Key.Home => 0,
            Key.End => tabs.Count - 1,
            Key.Left => (index + tabs.Count - 1) % tabs.Count,
            _ => (index + 1) % tabs.Count,
        };
        e.Handled = tabs[next].Focus();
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
    private bool _hasReport = true;

    internal void SetReportAvailable(bool available)
    {
        if (_hasReport == available) return;
        _hasReport = available;
        UpdateContent();
    }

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
        EstadoButton.Content = L10n.T(_hasReport ? "nav.estado" : "nav.home");
        ResolverButton.Visibility = EntregarButton.Visibility = _hasReport ? Visibility.Visible : Visibility.Collapsed;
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
        AutomationProperties.SetName(EstadoButton, (string)EstadoButton.Content);
        AutomationProperties.SetName(ResolverButton, L10n.T("nav.resolver"));
        AutomationProperties.SetName(InstalarButton, L10n.T("nav.instalar"));
        AutomationProperties.SetName(EntregarButton, reportTab);
        AutomationProperties.SetName(BancadaButton, bancadaTab);
        FitWidth();
    }

    private void PaintTab(System.Windows.Controls.Button button, bool active)
    {
        button.SetResourceReference(Control.ForegroundProperty, active ? "AccentTextBrush" : "BodyDimBrush");
        if (active) button.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
        else button.ClearValue(Control.BackgroundProperty);
        button.FontWeight = active ? FontWeights.Bold : FontWeights.Medium;
        AutomationProperties.SetItemStatus(button, active ? L10n.T("nav.current") : "");
        if (active) button.SetResourceReference(Control.BorderBrushProperty, "AccentTextBrush");
        else button.BorderBrush = Brushes.Transparent;
    }

    private void Estado_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "estado");
    private void Resolver_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "resolver");
    private void Instalar_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "instalar");
    private void Entregar_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "entregar");
    private void Bancada_Click(object sender, RoutedEventArgs e) => TabRequested?.Invoke(this, "bancada");
}
