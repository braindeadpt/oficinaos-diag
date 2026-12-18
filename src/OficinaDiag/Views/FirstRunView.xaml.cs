using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Profiles;

namespace OficinaDiag.Views;

/// <summary>
/// Primeira utilização (ecrã 8) — aparece só uma vez, quando ainda não há
/// perfil guardado. Escolhe-se a língua no topo e um dos três cartões; o
/// «Continuar» grava o perfil e entra na app. Os ecrãs são os mesmos para
/// todos os perfis — a escolha muda vocabulário, abertura e ações.
/// </summary>
public partial class FirstRunView : UserControl
{
    public event EventHandler<UserProfile>? Completed;

    private UserProfile _selected = UserProfile.Particular;

    public FirstRunView()
    {
        InitializeComponent();
        BuildCards();
        ApplyStrings();
        SizeChanged += (_, _) => CardsGrid.Columns = ActualWidth < 760 ? 1 : 3;
        Loaded += (_, _) => CardsGrid.Columns = ActualWidth < 760 ? 1 : 3;
        L10n.Changed += ApplyStrings;
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
    }

    private static readonly (string Code, string Name)[] Languages =
    {
        ("pt", "Português"),
        ("en", "English"),
        ("es", "Español"),
        ("fr", "Français"),
    };

    private bool _langReady;

    private void BuildCards()
    {
        foreach (var (code, name) in Languages)
            LangBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LangBox.SelectedItem = LangBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == L10n.Current) ?? LangBox.Items[0];
        _langReady = true;
    }

    private void ApplyStrings()
    {
        LangLabel.Text = L10n.T("firstrun.lang");
        TitleText.Text = L10n.T("firstrun.title");
        SubText.Text = L10n.T("firstrun.sub");
        ContinueButton.Content = L10n.T("firstrun.continue");
        NoteText.Text = L10n.T("firstrun.note");
        PaintCard(CardPersonal, "◱", "firstrun.card.personal.title", "firstrun.card.personal.desc");
        PaintCard(CardShop, "▤", "firstrun.card.shop.title", "firstrun.card.shop.desc");
        PaintCard(CardTech, "⚒", "firstrun.card.tech.title", "firstrun.card.tech.desc");
        PaintSelection();
    }

    private void PaintCard(Button card, string icon, string titleKey, string descKey)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var iconBox = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = icon,
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("OnAccentBrush"),
            },
        };
        iconBox.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        panel.Children.Add(iconBox);
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(titleKey),
            Margin = new Thickness(0, 12, 0, 0),
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("FgBrush"),
        });
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(descKey),
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("BodyDimBrush"),
        });
        card.Content = panel;
    }

    private void PaintSelection()
    {
        foreach (var (card, profile) in new[]
        {
            (CardPersonal, UserProfile.Particular),
            (CardShop, UserProfile.Balcao),
            (CardTech, UserProfile.Tecnico),
        })
        {
            var on = profile == _selected;
            card.BorderThickness = new Thickness(2);
            card.BorderBrush = (Brush)Application.Current.FindResource(on ? "AccentBrush" : "LineBrush");
            card.Background = (Brush)Application.Current.FindResource(on ? "AccentSoftBrush" : "PanelBrush");
        }
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _selected = ProfileStore.TryParse(tag, out var profile) ? profile : UserProfile.Particular;
        PaintSelection();
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_langReady || LangBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        L10n.Set(code); // o evento Changed re-aplica as strings deste ecrã
    }

    private void Continue_Click(object sender, RoutedEventArgs e) =>
        Completed?.Invoke(this, _selected);
}
