using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace OficinaDiag.Views;

/// <summary>
/// Consentimento do modo técnico (ecrã 9) — diálogo modal próprio, nunca
/// MessageBox. O botão fica desativado até se marcar a caixa e o texto ao
/// lado explica porquê. Quem aceita assume a responsabilidade; quem não
/// aceita fica no modo simples sem perder nada.
/// </summary>
public partial class TechnicianConsentDialog : Window
{
    public TechnicianConsentDialog()
    {
        InitializeComponent();
        DialogFit.Attach(this);
        ApplyStrings();
        L10n.Changed += ApplyStrings;
        Closed += (_, _) => L10n.Changed -= ApplyStrings;
    }

    private void ApplyStrings()
    {
        Title = L10n.T("techconsent.title");
        TitleText.Text = L10n.T("techconsent.title");
        IntroText.Text = L10n.T("techconsent.intro");
        ChangesTitle.Text = L10n.T("techconsent.changes");
        BulletsPanel.Children.Clear();
        foreach (var key in new[] { "techconsent.b1", "techconsent.b2", "techconsent.b3" })
        {
            // DockPanel e não StackPanel horizontal: a frase tem de partir linha.
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 5, Height = 5, Margin = new Thickness(2, 8, 10, 0), VerticalAlignment = VerticalAlignment.Top,
                Fill = (System.Windows.Media.Brush)Application.Current.FindResource("DimBrush"),
            };
            DockPanel.SetDock(dot, Dock.Left);
            line.Children.Add(dot);
            line.Children.Add(new TextBlock
            {
                Text = L10n.T(key),
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BodyDimBrush"),
            });
            BulletsPanel.Children.Add(line);
        }
        WarnText.Text = L10n.T("techconsent.warn");
        CheckText.Text = L10n.T("techconsent.check");
        EnterButton.Content = L10n.T("techconsent.enter");
        StayButton.Content = L10n.T("techconsent.stay");
        HintText.Text = L10n.T("techconsent.hint");
        FooterText.Text = L10n.T("techconsent.footer");
        AutomationProperties.SetName(ConsentCheck, L10n.T("techconsent.check"));
        AutomationProperties.SetName(EnterButton, L10n.T("techconsent.enter"));
        AutomationProperties.SetName(StayButton, L10n.T("techconsent.stay"));
    }

    private void Consent_Changed(object sender, RoutedEventArgs e)
    {
        EnterButton.IsEnabled = ConsentCheck.IsChecked == true;
        // O texto por baixo explica porquê: some quando já não é preciso.
        HintText.Visibility = EnterButton.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Clicar no cartão marca a caixa — o clique na própria caixa não borbulha até aqui.</summary>
    private void ConsentCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        ConsentCheck.IsChecked = ConsentCheck.IsChecked != true;

    private void Enter_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Stay_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
