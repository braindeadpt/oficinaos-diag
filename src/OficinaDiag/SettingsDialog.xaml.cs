using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Cloud;
using OficinaDiag.History;
using OficinaDiag.Profiles;

namespace OficinaDiag;

/// <summary>
/// Opções — idioma, tema e URL da cloud. Tema e idioma aplicam-se em preview
/// ao escolher; cancelar repõe o estado anterior.
/// </summary>
public partial class SettingsDialog : Window
{
    private readonly DiagConfig _config;
    private readonly ScanHistory? _history;
    private readonly string _origLang;
    private readonly string _origTheme;
    private readonly CancellationTokenSource _cts = new();
    private bool _closing;
    private bool _saving;
    private bool _embedded;
    private Window? _panelOwner;
    private bool _accepted;
    internal event Action<bool>? PanelClosed;

    public SettingsDialog(DiagConfig config, ScanHistory? history = null)
    {
        _config = config;
        _history = history;
        _origLang = L10n.Current;
        _origTheme = ThemeManager.Preference;
        InitializeComponent();
        // SizeToContent pode exceder a work area em ecrãs baixos: o MaxHeight
        // faz os campos rolar em vez de a janela sair do ecrã. Min(): um limite
        // mais apertado já definido (pelo XAML ou por quem chamou) manda.
        var wa = SystemParameters.WorkArea;
        MaxWidth = Math.Min(MaxWidth, wa.Width);
        MaxHeight = Math.Min(MaxHeight, wa.Height);
        // O piso nunca pode passar o limite, senão ganha-lhe (ver checklist).
        MinWidth = Math.Min(MinWidth, MaxWidth);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        ApplyStrings();
        ThemeManager.Changed += ApplyStrings;

        LangBox.SelectedItem = LangBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == L10n.Current) ?? LangBox.Items[0];
        var perfilAtual = ProfileStore.Load(config) ?? UserProfile.Balcao;
        ProfileParticular.IsChecked = perfilAtual == UserProfile.Particular;
        ProfileBalcao.IsChecked = perfilAtual == UserProfile.Balcao;
        ProfileTecnico.IsChecked = perfilAtual == UserProfile.Tecnico;
        CloudBox.Text = config.CloudUrl;
        AttendantBox.Text = config.AttendantName ?? "";
        // Retenção RGPD: 30 / 90 / sem limite (0).
        RetentionBox.SelectedItem = RetentionBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == config.HistoryRetentionDays.ToString())
            ?? RetentionBox.Items[1];
        CancelBtn.IsCancel = true;
        ClearHistoryBtn.Visibility = history is null ? Visibility.Collapsed : Visibility.Visible;


    }

    internal FrameworkElement TakePanelContent(Window owner)
    {
        if (Content is not FrameworkElement panel)
            throw new InvalidOperationException("Conteúdo das definições indisponível.");
        Content = null;
        panel.Resources.MergedDictionaries.Add(Resources);
        _panelOwner = owner;
        CancelBtn.IsCancel = false;
        _embedded = true;
        return panel;
    }

    private Window DialogOwner => _embedded ? _panelOwner! : this;

    private void ApplyStrings()
    {
        var temaAtual = ThemeManager.Preference is ThemeManager.System or ThemeManager.Fluent ? "system"
            : ThemeManager.Preference == ThemeManager.Escuro ? "escuro" : "claro";
        ThemeBox.SelectedItem = ThemeBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == temaAtual) ?? ThemeBox.Items[0];

        Title = L10n.T("set.title");
        HeaderText.Text = L10n.T("set.title");
        AutomationProperties.SetName(CloseSettingsBtn, L10n.T("ux6.close"));
        LangSection.Text = L10n.T("set.section.lang");
        ThemeSection.Text = L10n.T("set.section.theme");
        ProfileSection.Text = L10n.T("set.section.profile");
        ShopSection.Text = L10n.T("set.section.shop");
        HistSection.Text = L10n.T("set.section.hist");
        AdvancedSection.Header = L10n.T("set.section.advanced");
        CloudLabel.Text = L10n.T("set.cloud");
        AttendantLabel.Text = L10n.T("set.attendant");
        TokenLabel.Text = L10n.T("set.pairing.label");
        TokenHint.Text = _config.ShopTokenProtected is not null
            ? L10n.T("set.token.set") : L10n.T("set.token.unset");
        foreach (var item in ThemeBox.Items.OfType<ComboBoxItem>())
            item.Content = item.Tag?.ToString() switch
            {
                "claro" => L10n.T("theme.claro"),
                "escuro" => L10n.T("theme.escuro"),
                _ => L10n.T("theme.system"),
            };
        ProfileParticular.Content = L10n.T("profile.particular");
        ProfileBalcao.Content = L10n.T("profile.balcao");
        ProfileTecnico.Content = L10n.T("profile.tecnico");
        RetentionLabel.Text = L10n.T("set.hist.label");
        RetentionHint.Text = L10n.T("set.hist.hint");
        foreach (var item in RetentionBox.Items.OfType<ComboBoxItem>())
            item.Content = item.Tag?.ToString() switch
            {
                "30" => L10n.T("set.hist.30"),
                "90" => L10n.T("set.hist.90"),
                _ => L10n.T("set.hist.never"),
            };
        ClearHistoryBtn.Content = L10n.Btn("set.hist.clear");
        SaveBtn.Content = L10n.Btn("btn.save");
        CancelBtn.Content = L10n.Btn("btn.cancel");
        AutomationProperties.SetName(LangBox, LangSection.Text);
        AutomationProperties.SetName(ThemeBox, ThemeSection.Text);
        AutomationProperties.SetName(CloudBox, CloudLabel.Text);
        AutomationProperties.SetName(AttendantBox, AttendantLabel.Text);
        AutomationProperties.SetName(TokenBox, TokenLabel.Text);
        AutomationProperties.SetName(RetentionBox, RetentionLabel.Text);
        AutomationProperties.SetName(ClearHistoryBtn, ClearHistoryBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(SaveBtn, SaveBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(CancelBtn, CancelBtn.Content?.ToString() ?? "");
    }

    private void LangBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if ((LangBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() is not { } code) return;
        if (code == L10n.Current) return;
        L10n.Set(code);
        ApplyStrings(); // o evento Changed re-traduz a janela principal; esta re-aplica-se aqui
    }

    private void ThemeBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        var name = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "claro" => ThemeManager.Claro,
            "escuro" => ThemeManager.Escuro,
            _ => ThemeManager.System,
        };
        if (name == ThemeManager.Preference) return;
        ThemeManager.Apply(name);
    }

    private int SelectedRetention() =>
        (RetentionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() is { } tag
        && int.TryParse(tag, out var days) ? days : 90;

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_history is null) return;
        if (MessageBox.Show(DialogOwner, L10n.T("set.hist.confirm"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _history.ClearAll();
        MessageBox.Show(DialogOwner, L10n.T("set.hist.cleared"), Title,
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _closing) return;

        // Validação primeiro, mutação depois: cancelar ou falhar a meio deixa
        // _config exatamente como estava (URL inválida não fica meio gravada).
        string? validatedUrl = null;
        if (!string.IsNullOrWhiteSpace(CloudBox.Text))
        {
            var url = CloudBox.Text.Trim();
            if (!DiagConfig.TryValidateCloudUrl(url, out var uri))
            {
                AdvancedSection.IsExpanded = true;
                CloudBox.Focus();
                MessageBox.Show(DialogOwner, L10n.T("set.err.url"),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // http:// para a Internet envia o token Pro e dados do cliente em
            // claro — falha fechado, não é uma opção: só localhost/LAN de
            // testes passa (IsInsecureUrl já os exclui).
            if (DiagConfig.IsInsecureUrl(uri))
            {
                AdvancedSection.IsExpanded = true;
                CloudBox.Focus();
                MessageBox.Show(DialogOwner, L10n.T("set.warn.http"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            validatedUrl = url;
        }

        var pasted = TokenBox.Password;
        // Só o código de emparelhamento (XXXX-YYYY da app da loja) entra
        // aqui — é trocado na cloud por um token scoped "diag". Um token
        // completo colado é recusado: este PC nunca deve guardar poder
        // total sobre a loja.
        if (!string.IsNullOrEmpty(pasted) && !IntakeRules.IsPairingCode(pasted))
        {
            MessageBox.Show(DialogOwner, L10n.T("set.token.codeonly"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? token = null;
        string? shop = null;
        if (!string.IsNullOrEmpty(pasted))
        {
            _saving = true;
            SaveBtn.IsEnabled = false;
            try
            {
                var cloud = new CloudClient(_config);
                // O pairing tem de bater na URL que o utilizador acabou de
                // escrever, mesmo que ainda não esteja gravada em _config.
                if (validatedUrl is not null && DiagConfig.TryValidateCloudUrl(validatedUrl, out var vuri))
                    cloud.BaseUri = new Uri(vuri.ToString().TrimEnd('/') + "/");
                var (ok, t, s, err) = await cloud.RedeemPairingAsync(pasted, _cts.Token);
                // Fechado (X/Esc) enquanto o pedido corria: não tocar na
                // janela nem em _config — DialogResult aqui crashava a UI.
                if (_closing || (!_embedded && !IsLoaded)) return;
                if (!ok)
                {
                    MessageBox.Show(DialogOwner, err, Title,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                token = t;
                shop = s;
            }
            catch (OperationCanceledException) { return; }
            finally
            {
                _saving = false;
                if (!_closing && (_embedded || IsLoaded)) SaveBtn.IsEnabled = true;
            }
        }

        // Tudo validado e resolvido: gravar de uma vez, sem await pelo meio.
        if (validatedUrl is not null) _config.CloudUrl = validatedUrl;
        _config.Language = L10n.Current;
        _config.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "escuro" => ThemeManager.Escuro,
            "claro" => ThemeManager.Claro,
            _ => ThemeManager.System,
        };
        _config.HistoryRetentionDays = SelectedRetention();
        _config.AttendantName = string.IsNullOrWhiteSpace(AttendantBox.Text) ? null : AttendantBox.Text.Trim();
        _config.Profile = ProfileStore.ToStorage(
            ProfileTecnico.IsChecked == true ? UserProfile.Tecnico
            : ProfileParticular.IsChecked == true ? UserProfile.Particular
            : UserProfile.Balcao);
        if (token is not null) _config.SetShopToken(token, "diag");
        if (shop is not null) _config.PairedShopName = shop;

        // O aviso de emparelhamento abre ANTES de fechar: depois de
        // DialogResult = true a janela já não é dona de um MessageBox (o
        // utilizador via-o sem contexto, ou nem o via).
        if (shop is not null)
            MessageBox.Show(DialogOwner, L10n.F("set.paired", shop), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);

        Finish(true);
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e) => Finish(false);

    internal void CancelPanel() => Finish(false);

    private void Finish(bool accepted)
    {
        if (_closing) return;
        _accepted = accepted;
        if (!_embedded)
        {
            // As provas de teclado também abrem esta janela sem ShowDialog.
            if (accepted && System.Windows.Interop.ComponentDispatcher.IsThreadModal) DialogResult = true;
            else Close();
            return;
        }
        try { Cleanup(); }
        finally
        {
            try { PanelClosed?.Invoke(accepted); }
            finally { Close(); }
        }
    }
    internal void ReleaseUnused()
    {
        try { Cleanup(); }
        finally { Close(); }
    }
    private void Cleanup()
    {
        if (_closing) return;
        _closing = true;
        ThemeManager.Changed -= ApplyStrings;
        try { _cts.Cancel(); }
        finally
        {
            try
            {
                if (!_accepted)
                {
                    try { L10n.Set(_origLang); }
                    finally { ThemeManager.Apply(_origTheme); }
                }
            }
            finally { _cts.Dispose(); }
        }
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        _accepted = DialogResult == true || _accepted;
        Cleanup();
        base.OnClosing(e);
    }
}
