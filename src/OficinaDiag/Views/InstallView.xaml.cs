using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Install;
using OficinaDiag.Presentation;

namespace OficinaDiag.Views;

public partial class InstallView : UserControl
{
    private static readonly string[] Screens =
    [
        "a_ecra_inicial", "b_medicamento", "c_perguntar", "d_chamada", "f_edicao_contacto", "e_familia_principal"
    ];
    private int _image;
    private bool _familyLinked, _hasAccess, _familyPage;
    private string? _pendingVoucher;
    private InstallPlan _plan = new(CorujaCompatibility.NoDevice, "", null, TvBoxVerdict.Unknown);

    public event EventHandler<string?>? InstallRequested;
    public event EventHandler? UpdateRequested;
    public event EventHandler? ShopRequested;

    public InstallView()
    {
        InitializeComponent();
        ApplyStrings();
        Loaded += (_, _) => { L10n.Changed -= ApplyStrings; L10n.Changed += ApplyStrings; ApplyStrings(); };
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
    }

    internal void ShowFlow(FrameworkElement content)
    {
        Presentation.Visibility = Visibility.Collapsed;
        FlowHost.Content = content;
        FlowHost.Visibility = Visibility.Visible;
        FlowHost.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    internal void HideFlow()
    {
        FlowHost.Content = null;
        FlowHost.Visibility = Visibility.Collapsed;
        Presentation.Visibility = Visibility.Visible;
        InstallButton.Focus();
    }

    public void ClearSession()
    {
        ClearVoucher();
        HideInstallResult();
        ShowCompatLine(null);
        _image = 0;
        SetFamilyLinked(false);
        Features.Visibility = Visibility.Collapsed;
        Landing.Visibility = Visibility.Visible;
    }

    public void SetFamilyLinked(bool linked)
    {
        _familyLinked = linked;
        PaintScreen();
        if (Features.IsVisible) PaintFeatures();
    }

    public void SetAccess(bool hasAccess)
    {
        _hasAccess = hasAccess;
        UpdateAccess();
    }

    private void ClearVoucher()
    {
        _pendingVoucher = null;
        VoucherBox.Clear();
        VoucherError.Text = "";
        VoucherError.Visibility = Visibility.Collapsed;
    }

    public void SetPlan(InstallPlan plan)
    {
        var sameTarget = _plan.DeviceName == plan.DeviceName
            && _plan.Brand == plan.Brand && _plan.Model == plan.Model;
        var acceptsVoucher = plan.Compatibility is CorujaCompatibility.Compatible
            or CorujaCompatibility.UnknownVersion;
        if (!sameTarget || !acceptsVoucher) ClearVoucher();
        if (!sameTarget) SetFamilyLinked(false);
        _plan = plan;
        ApplyStrings();
    }
    private void ApplyStrings()
    {
        TitleText.Text = L10n.T("install.title");
        SubText.Text = L10n.T("install.sub");
        UserFeatures.Content = L10n.T("install.features.user");
        FamilyFeatures.Content = L10n.T("install.features.family");
        FeaturesBack.Content = L10n.T("ux6.back");
        PreviousImage.ToolTip = L10n.T("ux6.prev");
        NextImage.ToolTip = L10n.T("ux6.nextImage");
        System.Windows.Automation.AutomationProperties.SetName(PreviousImage, L10n.T("ux6.prev"));
        System.Windows.Automation.AutomationProperties.SetName(NextImage, L10n.T("ux6.nextImage"));
        System.Windows.Automation.AutomationProperties.SetName(VoucherBox, L10n.T("install.voucher"));
        UndoHeading.Text = L10n.T("ux6.how");
        UndoText.Text = L10n.T("install.undo");
        ApplyVoucherButton.Content = L10n.T("ux6.apply");
        ShopButton.Content = L10n.T("install.shop");
        VoucherLabel.Text = L10n.T("install.voucher");
        InstallButton.Content = L10n.T(CanUpdate ? "install.update" : "ux6.check");
        TvExpander.Visibility = _plan.TvBox == TvBoxVerdict.NotBox ? Visibility.Collapsed : Visibility.Visible;
        TvExpander.Header = L10n.T("install.tv.title");
        TvDesc.Text = L10n.T("install.tv.desc");
        TvUnavailable.Text = L10n.T("install.tv.unavailable");
        PaintTvVerdict();
        PaintScreen();
        if (Features.IsVisible) PaintFeatures();
        BulletsPanel.Children.Clear();
        var (compat, serve) = _plan.Compatibility switch
        {
            CorujaCompatibility.Compatible when _plan.Installed => (L10n.T("install.bullet.installed"), true),
            CorujaCompatibility.Compatible =>
                (L10n.F("install.bullet.compat", _plan.DeviceName, _plan.AndroidVersion ?? ""), true),
            CorujaCompatibility.TooOld =>
                (L10n.F("install.bullet.tooold", _plan.AndroidVersion ?? "?"), false),
            CorujaCompatibility.TvBox => (L10n.T("install.bullet.tvbox"), false),
            CorujaCompatibility.NotAndroid => (L10n.T("install.bullet.notandroid"), false),
            CorujaCompatibility.UnknownVersion => (L10n.T("install.bullet.compatunknown"), false),
            _ => (L10n.T("install.bullet.nodevice"), false),
        };
        AddBulletText(compat, serve);

        // O botão só se oferece onde a instalação pode correr: compatível, ou
        // versão por confirmar. Android velho, box, não-Android ou nenhum
        // aparelho — o botão desligado é a resposta honesta.
        UpdateAccess();
    }

    private void AddBulletText(string text, bool positive)
    {
        // Grid Auto/* e não StackPanel horizontal: este media o texto com
        // largura infinita e o Wrap nunca quebrava — o copy novo é comprido.
        var line = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        var sinal = new System.Windows.Shapes.Path
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 2, 9, 0),
            VerticalAlignment = VerticalAlignment.Top,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        sinal.SetResourceReference(System.Windows.Shapes.Path.DataProperty, positive ? "IconPass" : "IconWarn");
        sinal.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            positive ? "SuccessTextBrush" : "WarningTextBrush");
        var corpo = new TextBlock
        {
            Text = text,
            FontSize = 14,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("FgBrush"),
        };
        Grid.SetColumn(corpo, 1);
        line.Children.Add(sinal);
        line.Children.Add(corpo);
        BulletsPanel.Children.Add(line);
    }

    private void PaintTvVerdict()
    {
        var (key, brush) = _plan.TvBox switch
        {
            TvBoxVerdict.Box => ("install.tv.box", "PassBrush"),
            TvBoxVerdict.NotBox => ("install.tv.notbox", "FaintBrush"),
            _ => ("install.tv.unknown", "FaintBrush"),
        };
        TvVerdict.Text = L10n.T(key);
        TvDot.Background = (Brush)Application.Current.FindResource(brush);
    }


    private void PaintScreen()
    {
        int count = Screens.Length - (_familyLinked ? 0 : 1);
        _image = (_image + count) % count;
        var uri = new Uri($"pack://application:,,,/OficinaDiag;component/Assets/Coruja/{Screens[_image]}.png");
        if (RealScreen.Source is not System.Windows.Media.Imaging.BitmapImage current || current.UriSource != uri)
            RealScreen.Source = new System.Windows.Media.Imaging.BitmapImage(uri);
        ImagePosition.Text = $"{_image + 1} / {count}";
        System.Windows.Automation.AutomationProperties.SetName(RealScreen, L10n.T("ux6.preview") + " " + ImagePosition.Text);
    }

    /// <summary>Os cantos da captura seguem os do telemóvel desenhado à volta.</summary>
    private void RealScreen_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RealScreen.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), 14, 14);

    private void Previous_Click(object sender, RoutedEventArgs e) { _image--; PaintScreen(); }
    private void NextImage_Click(object sender, RoutedEventArgs e) { _image++; PaintScreen(); }

    private void Features_Click(object sender, RoutedEventArgs e)
    {
        _familyPage = sender == FamilyFeatures;
        Landing.Visibility = Visibility.Collapsed;
        Features.Visibility = Visibility.Visible;
        PaintFeatures();
        FeaturesScroll.ScrollToTop();
        FeaturesBack.Focus();
    }

    private void PaintFeatures()
    {
        FeaturesTitle.Text = L10n.T(_familyPage ? "install.features.family" : "install.features.user");
        FeatureLines.Children.Clear();
        var keys = _familyPage
            ? new[] { "install.family.offline", "install.family.online" }.Take(_familyLinked ? 2 : 1)
            : Enumerable.Range(1, 9).Select(i => "install.feature." + i);
        foreach (var key in keys)
        {
            var line = new TextBlock
            {
                Text = L10n.T(key), FontSize = 15, LineHeight = 22,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 14, 14)
            };
            line.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
            FeatureLines.Children.Add(line);
        }
    }

    private void FeaturesBack_Click(object sender, RoutedEventArgs e)
    {
        Features.Visibility = Visibility.Collapsed;
        Landing.Visibility = Visibility.Visible;
        (_familyPage ? FamilyFeatures : UserFeatures).Focus();
    }

    /// <summary>A Coruja já está ativa: atualizar é grátis e não pede código nem loja.</summary>
    private bool CanUpdate => _plan is { Installed: true, Compatibility: CorujaCompatibility.Compatible };

    private void UpdateAccess()
    {
        if (ApplyVoucherButton is null || InstallButton is null) return;
        bool entered = !string.IsNullOrWhiteSpace(VoucherBox.Text);
        bool canCheck = _hasAccess || _pendingVoucher is not null;
        PriceLabel.Text = L10n.T(canCheck ? "install.price.pending" : "ux6.noAccess");
        ApplyVoucherButton.IsEnabled = entered && _pendingVoucher is null;
        bool compatible = _plan.Compatibility is CorujaCompatibility.Compatible or CorujaCompatibility.UnknownVersion;
        VoucherPanel.Visibility = compatible && !CanUpdate ? Visibility.Visible : Visibility.Collapsed;
        ShopButton.Visibility = !compatible || CanUpdate || _hasAccess ? Visibility.Collapsed : Visibility.Visible;
        ShopButton.SetResourceReference(StyleProperty, canCheck ? "TermButton" : "TermStageButton");
        ShopButton.Tag = canCheck ? null : "ativo";
        InstallButton.IsEnabled = CanUpdate || compatible && canCheck && (!entered || _pendingVoucher is not null);
        if (_pendingVoucher is not null) VoucherError.Text = L10n.T("ux6.voucherPending");
    }

    private void Voucher_Changed(object sender, TextChangedEventArgs e)
    {
        _pendingVoucher = null;
        if (VoucherError is not null) VoucherError.Visibility = Visibility.Collapsed;
        UpdateAccess();
    }

    private void ApplyVoucher_Click(object sender, RoutedEventArgs e)
    {
        var voucher = VoucherBox.Text.Trim();
        if (voucher.Length == 0) return;
        var valid = VoucherFormat.IsValidOrEmpty(voucher);
        _pendingVoucher = valid ? voucher : null;
        VoucherError.Text = L10n.T(valid ? "ux6.voucherPending" : "install.voucher.invalid");
        VoucherError.SetResourceReference(TextBlock.ForegroundProperty, valid ? "BodyDimBrush" : "WarningTextBrush");
        VoucherError.Visibility = Visibility.Visible;
        UpdateAccess();
    }

    private void Shop_Click(object sender, RoutedEventArgs e) => ShopRequested?.Invoke(this, EventArgs.Empty);
    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (CanUpdate) UpdateRequested?.Invoke(this, EventArgs.Empty);
        else if (InstallButton.IsEnabled) InstallRequested?.Invoke(this, _pendingVoucher);
    }

    public void ShowCompatLine(string? text)
    {
        CompatCloudLine.Text = text ?? "";
        CompatCloudLine.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Mostra um erro/estado visível da instalação.</summary>
    public void ShowInstallResult(string messageKey)
    {
        InstallResult.Text = L10n.T(messageKey);
        InstallResult.Visibility = Visibility.Visible;
    }

    /// <summary>Esconde a linha de estado — o diálogo de erro ou a janela de
    /// execução tomam conta da conversa a partir daqui.</summary>
    public void HideInstallResult()
    {
        InstallResult.Text = "";
        InstallResult.Visibility = Visibility.Collapsed;
    }

}
