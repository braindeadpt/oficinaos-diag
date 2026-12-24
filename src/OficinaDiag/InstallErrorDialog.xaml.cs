using System.Windows;

namespace OficinaDiag;

/// <summary>
/// Erro da instalação antes de o plano abrir: frase simples com o que fazer,
/// texto técnico atrás do expansor, e as três ações — tentar outra vez,
/// contactar o suporte ou fechar. «Ver o que falhou» é o expansor, com o
/// detalhe copiável para enviar à loja.
/// </summary>
public sealed partial class InstallErrorDialog : Window
{
    private readonly Func<string, Task<bool>>? _supportSender;
    private readonly string _supportContext;

    public InstallErrorDialog(
        string simpleMessage,
        string? technicalDetail,
        bool allowRetry,
        Func<string, Task<bool>>? supportSender,
        string supportContext)
    {
        InitializeComponent();
        DialogFit.Attach(this);
        _supportSender = supportSender;
        _supportContext = supportContext;
        Title = L10n.T("install.error.title");
        TitleText.Text = L10n.T("install.error.title");
        MessageText.Text = simpleMessage;
        DetailsExpander.Header = L10n.T("install.error.whatfailed");
        DetailsText.Text = string.IsNullOrWhiteSpace(technicalDetail) ? simpleMessage : technicalDetail;
        RetryBtn.Content = L10n.Btn("recipe.retry");
        RetryBtn.Visibility = allowRetry ? Visibility.Visible : Visibility.Collapsed;
        SupportBtn.Content = L10n.Btn("recipe.support");
        SupportBtn.Visibility = supportSender is not null ? Visibility.Visible : Visibility.Collapsed;
        CloseBtn.Content = L10n.Btn("recipe.close");
    }

    /// <summary>Verdade quando o operador escolheu «Tentar outra vez».</summary>
    public bool RetryRequested { get; private set; }

    private TaskCompletionSource<bool>? _embeddedCompletion;
    internal void DismissEmbedded()
    {
        if (_embeddedCompletion?.TrySetResult(false) == true) Close();
    }

    internal Task<bool> ShowEmbeddedAsync(Action<FrameworkElement> show)
    {
        _embeddedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = Content as FrameworkElement ?? throw new InvalidOperationException();
        Content = null;
        var host = new System.Windows.Controls.ContentControl { Content = content };
        foreach (System.Collections.DictionaryEntry entry in Resources)
            host.Resources[entry.Key] = entry.Value;
        try { show(host); }
        catch { Close(); throw; }
        return _embeddedCompletion.Task;
    }

    private void Finish()
    {
        if (_embeddedCompletion is null) Close();
        else if (_embeddedCompletion.TrySetResult(RetryRequested)) Close();
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        RetryRequested = true;
        Finish();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Finish();

    private async void Support_Click(object sender, RoutedEventArgs e)
    {
        if (_supportSender is null) return;
        SupportBtn.IsEnabled = false;
        FeedbackText.Text = L10n.T("recipe.support.sending");
        FeedbackText.Visibility = Visibility.Visible;
        var sent = await _supportSender(_supportContext + "\n\n" + DetailsText.Text);
        FeedbackText.Text = L10n.T(sent ? "recipe.support.sent" : "recipe.support.failed");
        SupportBtn.IsEnabled = true;
    }
}
