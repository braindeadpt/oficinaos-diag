using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OficinaDiag.Reports;
using OficinaDiag.Tests;
using QRCoder;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    private QrWindow? _reportQrWindow;

    private void CloseReportShare()
    {
        _reportQrWindow?.Close();
        _reportQrWindow = null;
        _reportShareServer?.Dispose();
        _reportShareServer = null;
    }

    /// <summary>Etiqueta de balcão — modelo, serial, grau e QR; cola no saco do aparelho.</summary>
    private void Label_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        try
        {
            Log(LabelPrinter.Print(_report)
                ? L10n.T("log.label.printed")
                : L10n.T("log.label.cancel"));
        }
        catch (Exception ex) { Log(L10n.F("log.err", ex.Message)); }
    }

    /// <summary>Constrói a comparação Antes vs Agora se existir um scan anterior deste aparelho.</summary>
    private Presentation.DeliveryPlan? CurrentDeliveryComparison()
    {
        if (_report is null) return null;
        var previous = PreviousReportFor(_report);
        return previous is null ? null : Presentation.DeliveryPlanner.Build(_report, previous);
    }

    /// <summary>Vista cliente — linguagem simples, grau em destaque, sem chaves técnicas.</summary>
    private void Client_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var preview = new ClientPreviewDialog(_report, false, CurrentDeliveryComparison()) { Owner = this };
        if (preview.ShowDialog() != true) return;
        var dlg = new SaveFileDialog
        {
            Filter = L10n.T("dlg.client.filter"),
            FileName = $"cliente-{_report.CollectedAt:yyyyMMdd-HHmm}.html",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, preview.Html);
        }
        catch (Exception ex) { NotifyUser(L10n.F("log.err", ex.Message)); return; }
        NotifyUser(L10n.F("log.client.saved", dlg.FileName));
        OpenHtmlFile(dlg.FileName);
    }

    /// <summary>
    /// QR do relatório do cliente: serve o HTML já gerado na LAN com o mesmo
    /// token/rate-limit/bind privado do TestServer. A partilha morre quando a
    /// janela do QR fecha — o relatório não fica pendurado numa porta aberta.
    /// </summary>
    private void ShowReportQr()
    {
        if (_report is null) return;
        var preview = new ClientPreviewDialog(_report, true, CurrentDeliveryComparison()) { Owner = this };
        if (preview.ShowDialog() != true) return;
        try
        {
            CloseReportShare();
            var server = new TestServer(TestSession.StaticPage,
                preview.Html);
            if (!server.Start())
            {
                server.Dispose();
                NotifyUser(L10n.T("delivery.qr.fail"));
                return;
            }
            if (server.IsLoopbackOnly)
            {
                server.Dispose();
                NotifyUser(L10n.T("delivery.qr.nolan"));
                return;
            }
            _reportShareServer = server;
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(server.LanUrl, QRCodeGenerator.ECCLevel.M);
            var window = new QrWindow(data, report: true) { Owner = this };
            _reportQrWindow = window;
            window.Closed += (_, _) =>
            {
                server.Dispose();
                if (ReferenceEquals(_reportQrWindow, window)) _reportQrWindow = null;
                if (ReferenceEquals(_reportShareServer, server)) _reportShareServer = null;
            };
            window.Show();
            NotifyUser(L10n.T("delivery.qr.log"));
        }
        catch (Exception ex)
        {
            CloseReportShare();
            NotifyUser(L10n.F("log.err", ex.Message));
        }
    }

    /// <summary>
    /// Abre um ficheiro que acabámos de gravar — só .html: o nome vem do
    /// SaveFileDialog e o utilizador podia trocar a extensão à mão; com
    /// UseShellExecute isso corria a associação arbitrária da shell.
    /// </summary>
    private static void OpenHtmlFile(string path)
    {
        if (!path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = L10n.T("dlg.export.filter"),
            FileName = $"diag-{Reports.ReportBuilder.SafeFileToken(_report.Device.Serial)}-{_report.CollectedAt:yyyyMMdd-HHmm}",
        };
        if (dlg.ShowDialog() != true) return;
        var isHtml = !dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        try
        {
            File.WriteAllText(dlg.FileName,
                isHtml ? ReportBuilder.ToHtml(_report, ThemeManager.Current)
                       : ReportBuilder.ToJson(_report));
        }
        catch (Exception ex) { Log(L10n.F("log.err", ex.Message)); return; }
        Log(L10n.F("log.export.saved", dlg.FileName));
        // HTML é para ver/partilhar — abre já no browser predefinido.
        if (isHtml)
            OpenHtmlFile(dlg.FileName);
    }

    /// <summary>Relatório formal A4 para seguradora — dano + estado + carimbo da loja.</summary>
    private void Insurance_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dlg = new InsuranceDialog(_config) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Form is not { } form) return;
        var save = new SaveFileDialog
        {
            Filter = L10n.T("dlg.ins.filter"),
            FileName = $"seguradora-{Reports.ReportBuilder.SafeFileToken(_report.Device.Serial)}-{_report.CollectedAt:yyyyMMdd-HHmm}.html",
        };
        if (save.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(save.FileName, ReportBuilder.ToInsuranceHtml(_report, form));
        }
        catch (Exception ex) { Log(L10n.F("log.err", ex.Message)); return; }
        Log(L10n.F("log.ins.saved", save.FileName));
        // Abre já no browser — daí é imprimir ou gravar em PDF.
        OpenHtmlFile(save.FileName);
    }
}
