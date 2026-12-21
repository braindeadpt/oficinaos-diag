using System.Windows;
using System.Windows.Automation;
using OficinaDiag.Profiles;

namespace OficinaDiag.Views;

/// <summary>
/// Consentimento do bugreport dentro da app — nunca MessageBox. Balcão e
/// Particular recebem a pergunta sem jargão; Técnico mantém os termos reais.
/// </summary>
public partial class ScanConsentDialog : Window
{
    private readonly UserProfile _profile;

    public ScanConsentDialog(UserProfile profile)
    {
        _profile = profile;
        InitializeComponent();
        ApplyStrings();
        L10n.Changed += ApplyStrings;
        Closed += (_, _) => L10n.Changed -= ApplyStrings;
    }

    private void ApplyStrings()
    {
        var simple = _profile != UserProfile.Tecnico;
        var prefix = simple ? "scan.bugreport.simple" : "scan.bugreport.tech";
        Title = L10n.T(prefix + ".title");
        TitleText.Text = L10n.T(prefix + ".title");
        QuestionText.Text = L10n.T(prefix + ".question");
        BodyText.Text = L10n.T(prefix + ".body");
        YesButton.Content = L10n.T(prefix + ".yes");
        NoButton.Content = L10n.T(prefix + ".no");
        AutomationProperties.SetName(YesButton, YesButton.Content?.ToString() ?? "");
        AutomationProperties.SetName(NoButton, NoButton.Content?.ToString() ?? "");
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
