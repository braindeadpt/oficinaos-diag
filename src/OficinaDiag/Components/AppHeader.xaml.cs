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

    public static readonly DependencyProperty AssistantAvailableProperty =
        DependencyProperty.Register(nameof(AssistantAvailable), typeof(bool), typeof(AppHeader),
            new PropertyMetadata(false, OnProfileChanged));

    public AppHeader()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            TitleText.Visibility = ActualWidth < 960 ? Visibility.Collapsed : Visibility.Visible;
            BrandIcon.Visibility = ActualWidth < 790 ? Visibility.Collapsed : Visibility.Visible;
            MenuLabel.Visibility = ActualWidth < 790 ? Visibility.Collapsed : Visibility.Visible;
            UpdateProfileControl();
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
    public event EventHandler? AssistantRequested;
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

    /// <summary>O assistente está recolhido e pode ser aberto; fixo ao lado, o botão não existe.</summary>
    public bool AssistantAvailable
    {
        get => (bool)GetValue(AssistantAvailableProperty);
        set => SetValue(AssistantAvailableProperty, value);
    }

    public void FocusAssistantButton() => AssistantButton.Focus();

    /// <summary>
    /// Os três perfis lado a lado quando há espaço; numa janela estreita, uma
    /// lista. Esconder perfis ou deixar o cabeçalho cortar-se não é opção.
    /// </summary>
    private void UpdateProfileControl()
    {
        var compact = ActualWidth > 0 && ActualWidth < 960;
        ProfileSwitch.Visibility = ShowProfileSwitch && !compact ? Visibility.Visible : Visibility.Collapsed;
        ProfileList.Visibility = ShowProfileSwitch && compact ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _syncingProfile;

    private void ProfileList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingProfile || ProfileList.SelectedIndex < 0) return;
        var profile = Profiles[ProfileList.SelectedIndex];
        // Entrar em Técnico pode abrir o consentimento: só depois de a lista
        // fechar. Se for recusado, a lista volta ao perfil que está em uso.
        Dispatcher.InvokeAsync(() =>
        {
            if (profile != CurrentProfile) ProfileRequested?.Invoke(this, profile);
            UpdateContent();
        });
    }

    private static readonly UserProfile[] Profiles =
        [UserProfile.Particular, UserProfile.Balcao, UserProfile.Tecnico];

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
        MenuLabel.Text = L10n.T("nav.menu");
        AutomationProperties.SetName(MenuButton, L10n.T("ux.menu"));
        ParticularButton.Content = L10n.T("profile.particular");
        AutomationProperties.SetName(ParticularButton, L10n.T("profile.particular"));
        PaintProfile(ParticularButton, CurrentProfile == UserProfile.Particular);
        BalcaoButton.Content = L10n.T("profile.balcao");
        TecnicoButton.Content = L10n.T("profile.tecnico");
        AssistantButton.Content = L10n.T("assistant.title");
        AssistantButton.Visibility = AssistantAvailable ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(AssistantButton, L10n.T("assistant.title"));
        _syncingProfile = true;
        ProfileList.ItemsSource = new[] { L10n.T("profile.particular"), L10n.T("profile.balcao"), L10n.T("profile.tecnico") };
        ProfileList.SelectedIndex = Array.IndexOf(Profiles, CurrentProfile);
        AutomationProperties.SetName(ProfileList, L10n.T("header.profile"));
        _syncingProfile = false;
        UpdateProfileControl();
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

    private void Assistant_Click(object sender, RoutedEventArgs e) =>
        AssistantRequested?.Invoke(this, EventArgs.Empty);

    private void Settings_Click(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void Particular_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Particular);

    private void Balcao_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Balcao);

    private void Tecnico_Click(object sender, RoutedEventArgs e) =>
        ProfileRequested?.Invoke(this, UserProfile.Tecnico);
}
