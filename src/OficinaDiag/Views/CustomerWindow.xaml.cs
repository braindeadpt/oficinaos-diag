using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Ui;
using QRCoder;

namespace OficinaDiag.Views;

/// <summary>
/// Modo cliente em ecrã inteiro. Recebe apenas o CustomerPresentation — a
/// lista branca é imposta antes da janela, por isso esta classe não conhece o
/// relatório técnico nem o serial/IMEI.
/// </summary>
public partial class CustomerWindow : Window
{
    public CustomerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            L10n.Changed += ApplyStrings;
            ApplyStrings();
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
        SizeChanged += (_, e) =>
        {
            var escala = DialogMath.EscalaCliente(e.NewSize.Width, e.NewSize.Height);
            Root.LayoutTransform = new ScaleTransform(escala, escala);
        };
    }

    /// <summary>
    /// Vai para um monitor que não seja o do dono, em pixéis: com escalas
    /// diferentes, Left/Top nas unidades do dono falham o ecrã.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Owner is null || WindowState != WindowState.Normal
            || WindowMonitorHelper.Monitor(WindowMonitorHelper.Handle(Owner)) is not { } dono)
            return;
        foreach (var monitor in WindowMonitorHelper.Monitores())
        {
            if (monitor.Trabalho == dono.Trabalho) continue;
            WindowMonitorHelper.Mover(new WindowInteropHelper(this).Handle,
                monitor.Trabalho.Left, monitor.Trabalho.Top);
            return;
        }
    }

    private void ApplyStrings()
    {
        BackButton.Content = L10n.T("client.back");
        BrandingText.Text = L10n.T("client.branding");
        BatteryLabelText.Text = L10n.T("client.battery");
        QrText.Text = L10n.T("client.qr");
        AutomationProperties.SetName(BackButton, L10n.T("client.back"));
        AutomationProperties.SetName(BatteryMeter, L10n.T("client.battery"));
    }

    public void SetPresentation(CustomerPresentation presentation, string deviceFamily)
    {
        ShopNameText.Text = presentation.ShopName;
        DeviceText.Text = L10n.F("client.prefix", presentation.DeviceName);
        HeadlineText.Text = presentation.Headline;
        SubtitleText.Text = presentation.Subtitle;
        SubtitleText.Visibility = string.IsNullOrWhiteSpace(presentation.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        IssuesList.ItemsSource = presentation.Issues;
        Map.DeviceFamily = deviceFamily;
        Map.Markers = presentation.Markers
            .Select(m => new PhoneMapMarker(m.Zone, m.Number, m.Label, m.X, m.Y))
            .ToList();

        if (presentation.BatteryPercent is not { } percent)
        {
            BatteryPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            BatteryPanel.Visibility = Visibility.Visible;
            BatteryPercentText.Text = percent + " %";
            BatteryMeter.Value = percent;
            BatterySummaryText.Text = presentation.BatterySummary ?? "";
        }

        if (presentation.ReportQrPayload is not { Length: > 0 } payload)
        {
            QrCard.Visibility = Visibility.Collapsed;
            return;
        }
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        var fg = ThemeColor("FgBrush");
        var bg = ThemeColor("PanelBrush");
        var bytes = png.GetGraphic(8,
            [fg.R, fg.G, fg.B, 0xff], [bg.R, bg.G, bg.B, 0xff]);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        QrImage.Source = bmp;
        QrCard.Visibility = Visibility.Visible;
    }

    private static Color ThemeColor(string key) =>
        Application.Current.TryFindResource(key) is SolidColorBrush brush ? brush.Color : Colors.Black;

    private void Back_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
