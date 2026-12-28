using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OficinaDiag.Views;

internal enum FeedbackResult { Sent, Waiting, Failed }

/// <summary>«Comunicar um problema»: carregar em Enviar é o consentimento deste envio.</summary>
public partial class FeedbackDialog : Window
{
    private readonly Func<string, Task<FeedbackResult>> _send;

    internal FeedbackDialog(Func<string, Task<FeedbackResult>> send)
    {
        _send = send;
        InitializeComponent();
        DialogFit.Attach(this);
        Title = TitleText.Text = L10n.T("feedback.title");
        BodyText.Text = L10n.T("feedback.body");
        ProblemLabel.Text = L10n.T("feedback.label");
        SendButton.Content = L10n.T("feedback.send");
        CloseButton.Content = L10n.T("btn.cancel");
        AutomationProperties.SetName(ProblemBox, ProblemLabel.Text);
        Loaded += (_, _) => ProblemBox.Focus();
    }

    private void ProblemBox_TextChanged(object sender, TextChangedEventArgs e) =>
        SendButton.IsEnabled = !string.IsNullOrWhiteSpace(ProblemBox.Text);

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        SendButton.IsEnabled = false;
        ProblemBox.IsReadOnly = true;
        var result = await _send(ProblemBox.Text.Trim());
        ResultText.Text = L10n.T(result switch
        {
            FeedbackResult.Sent => "feedback.sent",
            FeedbackResult.Waiting => "feedback.waiting",
            _ => "feedback.failed",
        });
        ResultText.Visibility = Visibility.Visible;
        CloseButton.Content = L10n.T("btn.close");
        if (result != FeedbackResult.Failed) return;
        // O texto não se perde: a pessoa pode tentar outra vez ou copiá-lo.
        ProblemBox.IsReadOnly = false;
        SendButton.IsEnabled = true;
    }
}
