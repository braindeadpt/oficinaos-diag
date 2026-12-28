using System.Windows;
using System.Windows.Automation;

namespace OficinaDiag.Views;

/// <summary>
/// Uma pergunta de sim ou não dentro da app, nunca MessageBox. Serve a análise
/// profunda e o envio dos erros: só mudam os textos.
/// </summary>
public partial class ScanConsentDialog : Window
{
    private bool _embedded, _finished;
    internal event Action<bool>? PanelClosed;

    private readonly string _textPrefix;

    public ScanConsentDialog(string textPrefix = "scan.deep")
    {
        _textPrefix = textPrefix;
        InitializeComponent();
        DialogFit.Attach(this);
        ApplyStrings();
        L10n.Changed += ApplyStrings;
        Closed += (_, _) => Release();
    }

    private void ApplyStrings()
    {
        var prefix = _textPrefix;
        Title = L10n.T(prefix + ".title");
        TitleText.Text = L10n.T(prefix + ".title");
        QuestionText.Text = L10n.T(prefix + ".question");
        BodyText.Text = L10n.T(prefix + ".body");
        YesButton.Content = L10n.T(prefix + ".yes");
        NoButton.Content = L10n.T(prefix + ".no");
        AutomationProperties.SetName(YesButton, YesButton.Content?.ToString() ?? "");
        AutomationProperties.SetName(NoButton, NoButton.Content?.ToString() ?? "");
    }

    internal FrameworkElement TakePanelContent()
    {
        if (Content is not FrameworkElement panel)
            throw new InvalidOperationException("Conteúdo indisponível.");
        Content = null;
        panel.Resources.MergedDictionaries.Add(Resources);
        _embedded = true;
        return panel;
    }

    internal void ReleaseUnused()
    {
        _finished = true;
        Release();
        Close();
    }
    private void Release() => L10n.Changed -= ApplyStrings;

    internal void CancelPanel() => Finish(false);

    private void Finish(bool accepted)
    {
        if (_finished) return;
        _finished = true;
        if (!_embedded)
        {
            DialogResult = accepted;
            return;
        }
        Release();
        try { PanelClosed?.Invoke(accepted); }
        finally { Close(); }
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => Finish(true);

    private void No_Click(object sender, RoutedEventArgs e) => Finish(false);
}
