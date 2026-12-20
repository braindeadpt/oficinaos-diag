using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace OficinaDiag.Components;

/// <summary>Separadores do aparelho — Estado, Resolver, Instalar e Entregar.</summary>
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

    public DeviceNav()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateContent;
            L10n.Changed += UpdateContent;
            UpdateContent();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateContent;
    }

    public event EventHandler<string>? TabRequested;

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

    public string CurrentTab
    {
        get => (string)GetValue(CurrentTabProperty);
        set => SetValue(CurrentTabProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DeviceNav)d).UpdateContent();

    private bool _personal;
    public void SetPersonal(bool personal)
    {
        if (_personal == personal) return;
        _personal = personal;
        UpdateContent();
    }

    private void UpdateContent()
    {
        DeviceNameText.Text = DeviceName;
        DeviceStatusText.Text = DeviceStatus;
        EstadoButton.Content = L10n.T("nav.estado");
        ResolverButton.Content = L10n.T("nav.resolver");
        InstalarButton.Content = L10n.T("nav.instalar");
        var reportTab = L10n.T(_personal ? "ux.personal.report" : "nav.entregar");
        EntregarButton.Content = reportTab;
        PaintTab(EstadoButton, CurrentTab == "estado");
        PaintTab(ResolverButton, CurrentTab == "resolver");
        PaintTab(InstalarButton, CurrentTab == "instalar");
        PaintTab(EntregarButton, CurrentTab == "entregar");
        AutomationProperties.SetName(EstadoButton, L10n.T("nav.estado"));
        AutomationProperties.SetName(ResolverButton, L10n.T("nav.resolver"));
        AutomationProperties.SetName(InstalarButton, L10n.T("nav.instalar"));
        AutomationProperties.SetName(EntregarButton, reportTab);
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
}
