using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Components;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Zones;

namespace OficinaDiag.Views;

/// <summary>
/// Primeira utilização: aparece só uma vez, quando ainda não há perfil guardado.
/// Escolhe-se a língua e uma das três opções; o «Continuar» grava o perfil e entra
/// na app. Os ecrãs são os mesmos para todos os perfis: a escolha muda vocabulário,
/// abertura e ações.
/// </summary>
public partial class FirstRunView : UserControl
{
    /// <summary>Uma pergunta só não precisa da janela inteira do programa.</summary>
    public const double WindowWidth = 940, WindowHeight = 600;

    public event EventHandler<UserProfile>? Completed;

    private UserProfile _selected = UserProfile.Particular;

    public FirstRunView()
    {
        InitializeComponent();
        foreach (var (code, name) in Languages)
            LangBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LangBox.SelectedItem = LangBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == L10n.Current) ?? LangBox.Items[0];
        _langReady = true;
        Cable.SetConnected(true);
        ApplyStrings();
        ShowPreview();
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        Cable.SizeChanged += (_, _) => Cable.AlignTo(Phone);
        PhoneViewport.SizeChanged += (_, _) => Cable.AlignTo(Phone);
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

    private readonly bool _langReady;

    private void ApplyResponsiveLayout()
    {
        var low = ActualHeight < 520;
        // Sem espaço para os dois, a pergunta ganha ao desenho.
        var stage = ActualWidth >= 780;
        Stage.Visibility = stage ? Visibility.Visible : Visibility.Collapsed;
        StageColumn.Width = new GridLength(stage ? Math.Clamp(ActualWidth * 0.35, 280, 520) : 0);
        PhoneViewport.Height = Math.Clamp(ActualHeight - 220, 230, 460);
        Choices.Margin = low ? new Thickness(28, 10, 28, 12) : new Thickness(36, 18, 36, 22);
        TitleText.FontSize = low ? 24 : 30;
        SubText.Visibility = low ? Visibility.Collapsed : Visibility.Visible;
        Options.Margin = new Thickness(0, low ? 10 : 16, 0, 3);
        foreach (var option in Options.Children.OfType<RadioButton>())
        {
            option.Padding = low ? new Thickness(14, 7, 14, 7) : new Thickness(16, 12, 16, 12);
            option.Margin = new Thickness(0, 3, 0, low ? 4 : 7);
        }
    }

    private void ApplyStrings()
    {
        LangLabel.Text = L10n.T("firstrun.lang");
        AutomationProperties.SetName(LangBox, LangLabel.Text);
        TitleText.Text = L10n.T("firstrun.title");
        SubText.Text = L10n.T("firstrun.sub");
        ContinueButton.Content = L10n.T("firstrun.continue");
        NoteText.Text = L10n.T("firstrun.note");
        Describe(CardPersonal, "personal");
        Describe(CardShop, "shop");
        Describe(CardTech, "tech");
    }

    private static void Describe(RadioButton option, string key)
    {
        var title = new TextBlock
        {
            Text = L10n.T($"firstrun.card.{key}.title"), FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        var description = new TextBlock
        {
            Text = L10n.T($"firstrun.card.{key}.desc"), Margin = new Thickness(0, 2, 0, 0), FontSize = 13, LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
        };
        description.SetResourceReference(TextBlock.ForegroundProperty, "BodyDimBrush");
        option.Content = new StackPanel { Children = { title, description } };
        AutomationProperties.SetName(option, title.Text);
        AutomationProperties.SetHelpText(option, description.Text);
    }

    private void Choice_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        _selected = sender == CardShop ? UserProfile.Balcao : sender == CardTech ? UserProfile.Tecnico : UserProfile.Particular;
        ShowPreview();
    }

    /// <summary>Em casa o pulso, na loja os problemas assinalados, na bancada o interior. Sem valores: nada foi medido.</summary>
    private void ShowPreview()
    {
        // A nota fala da loja; escondida guarda o lugar, para o botão não saltar.
        NoteText.Visibility = _selected == UserProfile.Particular ? Visibility.Hidden : Visibility.Visible;
        Phone.Markers = _selected == UserProfile.Balcao
            ? new[] { new PhoneMapMarker(DeviceZone.Screen, 1, "", 0.72, 0.33), new PhoneMapMarker(DeviceZone.Screen, 2, "", 0.3, 0.78) }
            : null;
        Phone.ShowInside(_selected == UserProfile.Tecnico ? new DeviceXRay(null, "", null, null) : null);
        if (_selected == UserProfile.Balcao) Phone.PlayMarkers(new Dictionary<int, double> { [1] = 60, [2] = 260 });
        else if (_selected == UserProfile.Tecnico) Phone.PlayInside();
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_langReady || LangBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        L10n.Set(code); // o evento Changed re-aplica as strings deste ecrã
    }

    private void Continue_Click(object sender, RoutedEventArgs e) =>
        Completed?.Invoke(this, _selected);
}
