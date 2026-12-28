using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag.Views;

/// <summary>«Verificar espionagem»: só para quem está ao computador. Não remove nada nem escreve em lado nenhum.</summary>
public partial class WatchView : UserControl
{
    public WatchView() => InitializeComponent();

    public event EventHandler? CloseRequested;
    public event EventHandler? ServiceRequested;

    /// <param name="service">Oferece o serviço com IA: só com uma leitura feita agora, e nunca num iPhone.</param>
    internal void SetPage(WatchPage page, bool service)
    {
        BackButton.Content = L10n.T("watch.back");
        AutomationProperties.SetName(BackButton, L10n.T("watch.back"));
        TitleText.Text = L10n.T("watch.title");
        ResultGlyph.Status = page.Glyph;
        ResultTitle.Text = page.Title;
        ResultBody.Text = page.Body;
        Fill(AppsList, page.Apps.Select(a =>
        {
            var line = L10n.F(a.Kind == WatchAppKind.Spyware ? "watch.app.spyware" : "watch.app.control", a.Family, a.Package);
            return a.BySigner ? L10n.F("watch.app.bysigner", line) : line;
        }));
        AdviceTitle.Text = L10n.T("watch.advice");
        Fill(AdviceList, page.Advice, numbered: true);
        AdvicePanel.Visibility = page.Advice.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SignalsTitle.Text = L10n.T("watch.signals");
        Fill(SignalsList, page.Signals);
        SignalsPanel.Visibility = page.Signals.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HelpTitle.Text = L10n.T("watch.help");
        Fill(HelpList, L10n.T("watch.help.contacts").Split('\n'));
        PrivacyText.Text = L10n.T(service ? "watch.service.privacy" : "watch.privacy");
        ServiceCard.Visibility = service ? Visibility.Visible : Visibility.Collapsed;
        ServiceTitle.Text = L10n.T("watch.service.title");
        ServiceText.Text = L10n.T("watch.service.text");
        ServiceButton.Content = L10n.T("watch.service.start");
        AutomationProperties.SetName(ServiceButton, L10n.T("watch.service.start"));
    }

    internal void FocusBack() => BackButton.Focus();

    private static void Fill(Panel list, IEnumerable<string> lines, bool numbered = false)
    {
        list.Children.Clear();
        foreach (var line in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (numbered)
            {
                var number = new TextBlock { Text = $"{list.Children.Count + 1}.", Width = 24, FontSize = 14, LineHeight = 21, FontWeight = FontWeights.Bold };
                number.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
                row.Children.Add(number);
            }
            var text = new TextBlock { Text = line, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
            row.Children.Add(text);
            list.Children.Add(row);
        }
    }

    private void Service_Click(object sender, RoutedEventArgs e) => ServiceRequested?.Invoke(this, EventArgs.Empty);

    private void Back_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
