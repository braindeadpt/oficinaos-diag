using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace OficinaDiag;

/// <summary>Identifica o destino antes de o cliente ler o código.</summary>
public sealed class QrWindow : Window
{
    public QrWindow(QRCodeData data, bool report = false)
    {
        Title = L10n.T(report ? "share.current" : "ux.tests");
        Width = 370; Height = 460;
        // Com dono, o DialogFit centra no monitor dele; a imagem encolhe com a janela.
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        DialogFit.Attach(this);
        Topmost = true;

        var fg = ThemeColor("FgBrush");
        var bg = ThemeColor("PanelBrush");
        Background = new SolidColorBrush(bg);

        using var png = new PngByteQRCode(data);
        // Manter a zona branca e a polaridade do QR mesmo no tema escuro.
        var bytes = png.GetGraphic(12);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();

        var panel = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = Title, FontSize = 21, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(fg), TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
        });
        header.Children.Add(new TextBlock
        {
            Text = L10n.T("qr.text"), FontSize = 14, TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(fg),
            FontFamily = (FontFamily)Application.Current.TryFindResource("UiFont")
                ?? new FontFamily("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform });
        Content = panel;
    }

    private static Color ThemeColor(string key) =>
        Application.Current.TryFindResource(key) is SolidColorBrush b ? b.Color : Colors.Black;
}
