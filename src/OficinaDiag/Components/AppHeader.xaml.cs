using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Profiles;

namespace OficinaDiag.Components;

/// <summary>Cabeçalho global do redesenho: marca, modo cliente, perfil e definições.</summary>
public partial class AppHeader : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty CurrentProfileProperty =
        DependencyProperty.Register(nameof(CurrentProfile), typeof(UserProfile), typeof(AppHeader),
            new PropertyMetadata(UserProfile.Balcao, OnProfileChanged));
    public static readonly DependencyProperty ShowProfileSwitchProperty =
        DependencyProperty.Register(nameof(ShowProfileSwitch), typeof(bool), typeof(AppHeader),
            new PropertyMetadata(true, OnProfileChanged));
    public static readonly DependencyProperty ShowClientAvailableProperty =
        DependencyProperty.Register(nameof(ShowClientAvailable), typeof(bool), typeof(AppHeader),
            new PropertyMetadata(true, OnProfileChanged));

    public AppHeader()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            TitleText.Visibility = ActualWidth < 880 ? Visibility.Collapsed : Visibility.Visible;
            BrandIcon.Visibility = ActualWidth < 790 ? Visibility.Collapsed : Visibility.Visible;
        };
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateContent;
            L10n.Changed += UpdateContent;
            UpdateContent();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateContent;
    }

    public event RoutedEventHandler? MenuRequested;
    private void Menu_Click(object sender, RoutedEventArgs e) => MenuRequested?.Invoke(MenuButton, e);

    public event EventHandler? ShowClientRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler<UserProfile>? ProfileRequested;

    public UserProfile CurrentProfile
    {
        get => (UserProfile)GetValue(CurrentProfileProperty);
        set => SetValue(CurrentProfileProperty, value);
    }

    public bool ShowProfileSwitch
    {
        get => (bool)GetValue(ShowProfileSwitchProperty);
        set => SetValue(ShowProfileSwitchProperty, value);
    }

    public bool ShowClientAvailable
    {
        get => (bool)GetValue(ShowClientAvailableProperty);
        set => SetValue(ShowClientAvailableProperty, value);
    }

    private static void OnProfileChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AppHeader)d).UpdateContent();

    private void UpdateContent()
    {
        TitleText.Text = "OficinaOS Diag";
        ShowClientButton.Content = L10n.T("header.showclient");
        ShowClientButton.Visibility = ShowClientAvailable ? Visibility.Visible : Visibility.Collapsed;
        ShowClientButton.SetResourceReference(Control.ForegroundProperty, "AccentTextBrush");
        ShowClientButton.SetResourceReference(Control.BorderBrushProperty, "AccentTextBrush");
        SettingsButton.ToolTip = L10n.T("btn.settings");
        MenuButton.ToolTip = L10n.T("ux.menu");
        AutomationProperties.SetName(MenuButton, L10n.T("ux.menu"));
        ParticularButton.Content = L10n.T("profile.particular");
        AutomationProperties.SetName(ParticularButton, L10n.T("profile.particular"));
        PaintProfile(ParticularButton, CurrentProfile == UserProfile.Particular);
        BalcaoButton.Content = L10n.T("profile.balcao");
        TecnicoButton.Content = L10n.T("profile.tecnico");
        ProfileSwitch.Visibility = ShowProfileSwitch ? Visibility.Visible : Visibility.Collapsed;
        PaintProfile(BalcaoButton, CurrentProfile == UserProfile.Balcao);
        PaintProfile(TecnicoButton, CurrentProfile == UserProfile.Tecnico);
        AutomationProperties.SetName(ShowClientButton, L10n.T("header.showclient"));
        AutomationProperties.SetName(SettingsButton, L10n.T("set.title"));
        AutomationProperties.SetName(BalcaoButton, L10n.T("profile.balcao"));
        AutomationProperties.SetName(TecnicoButton, L10n.T("profile.tecnico"));
    }

    private void PaintProfile(System.Windows.Controls.Button button, bool active)
    {
        button.ClearValue(Control.BackgroundProperty);
        if (active) button.SetResourceReference(Control.BackgroundProperty, "PanelBrush");
        else button.Background = Brushes.Transparent;
        button.SetResourceReference(Control.ForegroundProperty, active ? "FgBrush" : "DimBrush");
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ShowClient_Click(object sender, RoutedEventArgs e) =>
        ShowClientRequested?.Invoke(this, EventArgs.Empty);

    private void Settings_Click(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void Particular_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Particular);

    private void Balcao_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Balcao);

    private void Tecnico_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Tecnico);
}
