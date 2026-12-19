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
        SizeChanged += (_, _) =>
        {
            var columns = ActualWidth < 840 ? 1 : 3;
            TitleText.FontSize = columns == 1 ? 26 : 32;
            SubText.Visibility = columns == 1 && ActualHeight < 525 ? Visibility.Collapsed : Visibility.Visible;
            CardsGrid.Margin = new Thickness(0, columns == 1 ? 9 : 16, 0, 0);
            if (CardsGrid.Columns != columns) { CardsGrid.Columns = columns; ApplyStrings(); }
        };
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            L10n.Changed += ApplyStrings;
            ApplyStrings();
        };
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
        PaintCard(CardPersonal, "M5,1 H17 Q19,1 19,3 V21 Q19,23 17,23 H5 Q3,23 3,21 V3 Q3,1 5,1 Z M9,19 H13", "firstrun.card.personal.title", "firstrun.card.personal.desc");
        PaintCard(CardShop, "M2,9 L5,2 H19 L22,9 Q19,14 15,9 Q12,14 9,9 Q5,14 2,9 M4,12 V22 H20 V12 M10,22 V15 H15 V22", "firstrun.card.shop.title", "firstrun.card.shop.desc");
        PaintCard(CardTech, "M14,3 A6,6 0 0 0 7,10 L1,17 Q0,19 2,21 Q4,23 6,22 L13,15 A6,6 0 0 0 21,7 L17,11 L13,10 L11,6 Z", "firstrun.card.tech.title", "firstrun.card.tech.desc");
        PaintSelection();
    }

    private void PaintCard(Button card, string icon, string titleKey, string descKey)
    {
        var compact = CardsGrid.Columns == 1;
        card.Margin = compact ? new Thickness(0, 3, 0, 3) : new Thickness(6, 0, 6, 0);
        card.Padding = compact ? new Thickness(10, 5, 10, 5) : new Thickness(18);
        var panel = new StackPanel();
        var body = new DockPanel { MinWidth = compact ? 480 : 0 };
        System.Windows.Automation.AutomationProperties.SetName(card, L10n.T(titleKey));
        var iconBox = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(icon),
                Width = 23, Height = 23, Stretch = Stretch.Uniform,
                Stroke = (Brush)FindResource("OnAccentBrush"),
                StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            },
        };
        iconBox.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        DockPanel.SetDock(iconBox, compact ? Dock.Left : Dock.Top);
        if (compact) iconBox.Margin = new Thickness(0, 0, 14, 0);
        body.Children.Add(iconBox);
        body.Children.Add(panel);
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(titleKey),
            Margin = new Thickness(0, compact ? 0 : 14, 0, 0),
            FontSize = compact ? 16 : 18,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("FgBrush"),
        });
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T(descKey),
            Margin = new Thickness(0, compact ? 2 : 6, 0, 0),
            FontWeight = FontWeights.Normal,
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("BodyDimBrush"),
        });
        card.Content = body;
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
            System.Windows.Automation.AutomationProperties.SetItemStatus(card, on ? L10n.T("firstrun.continue") : "");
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
