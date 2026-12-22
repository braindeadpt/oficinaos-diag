using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag.Devices;
using OficinaDiag.Reports;

namespace OficinaDiag;

public sealed class ClientPreviewDialog : Window
{
    private readonly DeviceReport _report;
    private readonly WebBrowser _browser = new();
    private MemoryStream? _previewStream;
    private readonly CheckBox _serial = new() { Content = L10n.T("share.serial") };
    private readonly CheckBox _notes = new() { Content = L10n.T("share.notes") };
    private readonly CheckBox _photos = new() { Content = L10n.T("share.photos") };
    private readonly CheckBox _restricted = new() { Content = L10n.T("share.restricted") };
    public string Html { get; private set; } = "";

    public ClientPreviewDialog(DeviceReport report, bool qr)
    {
        _report = report;
        Title = L10n.T("share.title");
        Width = 780;
        Height = 650;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "FgBrush");
        var root = new DockPanel { Margin = new Thickness(16) };
        var options = new StackPanel();
        DockPanel.SetDock(options, Dock.Top);
        root.Children.Add(options);
        options.Children.Add(new TextBlock { Text = L10n.T("share.current"), FontWeight = FontWeights.SemiBold });
        var checks = new WrapPanel { Margin = new Thickness(0, 10, 0, 10) };
        options.Children.Add(checks);
        foreach (var check in new[] { _serial, _notes, _photos, _restricted })
        {
            check.SetResourceReference(ForegroundProperty, "FgBrush");
            check.Margin = new Thickness(0, 0, 14, 4);
            checks.Children.Add(check);
            check.Checked += (_, _) => Refresh();
            check.Unchecked += (_, _) => Refresh();
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var cancel = new Button { Content = L10n.T("btn.cancel"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        cancel.SetResourceReference(StyleProperty, "TermButton");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(cancel);
        var accept = new Button { Content = L10n.T(qr ? "share.qr" : "share.save"), MinWidth = 110, IsDefault = true };
        accept.SetResourceReference(StyleProperty, "TermStageButton");
        accept.Tag = "ativo";
        accept.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(accept);
        root.Children.Add(_browser);
        Content = root;
        Loaded += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _previewStream?.Dispose();
            _previewStream = null;
            _browser.Dispose();
        };
    }

    private void Refresh()
    {
        Html = ReportBuilder.ToClientHtml(_report, new(_serial.IsChecked == true,
            _notes.IsChecked == true, _photos.IsChecked == true, _restricted.IsChecked == true));
        // Usa o mesmo documento completo que segue para o ficheiro ou QR.
        // O controlo consome o stream de forma assíncrona, sem ficheiro temporário.
        var previous = _previewStream;
        var next = new MemoryStream(Encoding.UTF8.GetBytes(Html), writable: false);
        _previewStream = next;
        _browser.NavigateToStream(next);
        previous?.Dispose();
    }
}
