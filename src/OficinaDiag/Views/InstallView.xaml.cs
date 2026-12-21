using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Install;
using OficinaDiag.Presentation;

namespace OficinaDiag.Views;

/// <summary>
/// Preparação da Coruja. A confirmação e a execução ficam na janela da sessão.
/// </summary>
public partial class InstallView : UserControl
{
    public event EventHandler<string?>? InstallRequested;
    public event EventHandler? ShopRequested;
    private bool _hasAccess;
    public void ClearSession()
    {
        VoucherBox.Clear();
        InstallResult.Text = "";
        InstallResult.Visibility = Visibility.Collapsed;
        CompatCloudLine.Visibility = Visibility.Collapsed;
    }

    public void SetAccess(bool hasAccess)
    {
        _hasAccess = hasAccess;
        UpdateAccess();
    }

    private void UpdateAccess()
    {
        if (ShopButton is null || VoucherBox is null || InstallButton is null || ResetWarning is null) return;
        var access = _hasAccess || (!string.IsNullOrWhiteSpace(VoucherBox.Text)
            && VoucherFormat.IsValidOrEmpty(VoucherBox.Text));
        ShopButton.Visibility = _hasAccess ? Visibility.Collapsed : Visibility.Visible;
        ResetWarning.Visibility = access ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.IsEnabled = access && _plan.Compatibility
            is CorujaCompatibility.Compatible or CorujaCompatibility.UnknownVersion;
    }

    private void Shop_Click(object sender, RoutedEventArgs e) => ShopRequested?.Invoke(this, EventArgs.Empty);

    private InstallPlan _plan = new(CorujaCompatibility.NoDevice, "", null, TvBoxVerdict.Unknown);

    public InstallView()
    {
        InitializeComponent();
        ApplyStrings();
        L10n.Changed += ApplyStrings;
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
    }

    public void SetPlan(InstallPlan plan)
    {
        _plan = plan;
        ApplyStrings();
    }

    private void ApplyStrings()
    {
        TitleText.Text = L10n.T("install.title");
        SubText.Text = L10n.T("install.sub");
        SampleCaption.Text = L10n.T("install.sample.caption");
        PaintSampleTile(SampleCall1, L10n.T("install.sample.call1"), true, false);
        PaintSampleTile(SampleCall2, L10n.T("install.sample.call2"), true, false);
        PaintSampleTile(SamplePhotos, L10n.T("install.sample.photos"), false, false);
        PaintSampleTile(SampleMessages, L10n.T("install.sample.messages"), false, false);
        PaintSampleTile(SampleHelp, L10n.T("install.sample.help"), true, true);

        BuildBullets();

        PriceLabel.Text = L10n.T("install.price.pending");
        PromoText.Visibility = Visibility.Collapsed;
        ShopButton.Content = L10n.T("install.shop");
        ResetWarningText.Text = L10n.T("install.reset.warning");
        ReinstallsText.Visibility = Visibility.Collapsed;
        VoucherLabel.Text = L10n.T("install.voucher");
        VoucherNote.Text = L10n.T("install.voucher.access");
        VoucherError.Text = L10n.T("install.voucher.invalid");
        InstallButton.Content = L10n.T("install.requirements");
        // A instalação real não é uma operação de «2 minutos»: o texto antigo
        // ficava ao lado de um botão que não correspondia ao trabalho real.
        InstallHint.Visibility = Visibility.Collapsed;

        BuildSteps();

        TvExpander.Visibility = _plan.TvBox == TvBoxVerdict.NotBox ? Visibility.Collapsed : Visibility.Visible;
        TvExpander.Header = L10n.T("install.tv.title");
        TvDesc.Text = L10n.T("install.tv.desc");
        TvUnavailable.Text = L10n.T("install.unavailable");
        PaintTvVerdict();
    }

    private static void PaintSampleTile(Border tile, string text, bool whiteText, bool centered)
    {
        var brush = whiteText ? Brushes.White : (Brush)Application.Current.FindResource("CorujaSampleTileTextBrush");
        var icon = tile.Name switch
        {
            "SamplePhotos" => "M4,3 H20 Q22,3 22,5 V19 Q22,21 20,21 H4 Q2,21 2,19 V5 Q2,3 4,3 Z M2,18 L8,12 L12,16 L17,11 L22,16 M9,8 A2,2 0 1 1 5,8 A2,2 0 1 1 9,8 Z",
            "SampleMessages" => "M5,3 H19 Q22,3 22,6 V15 Q22,18 19,18 H10 L4,22 V18 Q2,18 2,15 V6 Q2,3 5,3 Z M7,9 H17 M7,13 H13",
            "SampleHelp" => "M12,2 A10,10 0 1 1 11.99,2 Z M12,7 V13 M12,16 V17",
            _ => "M3,3 Q1,6 5,13 Q10,21 18,22 L22,18 L16,13 L13,16 Q9,14 8,11 L11,8 L6,2 Z"
        };
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(icon), Stroke = brush, StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, Width = 27, Height = 27, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 0, 9)
        });
        panel.Children.Add(new TextBlock
        {
            Text = text, TextAlignment = TextAlignment.Center, FontSize = centered ? 15 : 12,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = brush
        });
        tile.Child = panel;
    }

    private void BuildBullets()
    {
        BulletsPanel.Children.Clear();
        AddBullet("install.bullet.revert");
        // O terceiro ponto é o da compatibilidade — e não é sempre boa notícia.
        // Um ✓ verde ao lado de «precisa de Android 9» mentia: os estados que
        // não servem levam o sinal de aviso, não o visto.
        var (compat, serve) = _plan.Compatibility switch
        {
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

    private void AddBullet(string key) => AddBulletText(L10n.T(key), positive: true);

    private void AddBulletText(string text, bool positive)
    {
        // Grid Auto/* e não StackPanel horizontal: este media o texto com
        // largura infinita e o Wrap nunca quebrava — o copy novo é comprido.
        var line = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        var sinal = new TextBlock
        {
            Text = positive ? "✓" : "⚠",
            Margin = new Thickness(0, 0, 9, 0),
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)Application.Current.FindResource(positive ? "PassBrush" : "WarningTextBrush"),
        };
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

    private void BuildSteps()
    {
        StepsPanel.Children.Clear();
        var active = (Brush)Application.Current.FindResource("AccentBrush");
        var idle = (Brush)Application.Current.FindResource("LineBrush");
        foreach (var (n, key) in new[] { (1, "install.step1"), (2, "install.step2"), (3, "install.step3") })
        {
            var step = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 20, 6),
                VerticalAlignment = VerticalAlignment.Center,
            };
            step.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = n == 1 ? active : idle,
                Child = new TextBlock
                {
                    Text = n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = n == 1
                        ? (Brush)Application.Current.FindResource("OnAccentBrush")
                        : (Brush)Application.Current.FindResource("BodyDimBrush"),
                },
            });
            step.Children.Add(new TextBlock
            {
                Text = L10n.T(key),
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("BodyDimBrush"),
            });
            StepsPanel.Children.Add(step);
        }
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

    private void Voucher_Changed(object sender, TextChangedEventArgs e)
    {
        var valid = VoucherFormat.IsValidOrEmpty(VoucherBox.Text);
        VoucherError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        UpdateAccess();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (!VoucherFormat.IsValidOrEmpty(VoucherBox.Text)) return;
        var voucher = string.IsNullOrWhiteSpace(VoucherBox.Text) ? null : VoucherBox.Text.Trim();
        InstallRequested?.Invoke(this, voucher);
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

    /// <summary>
    /// Estreito: o passo-a-passo e os cartões vêm primeiro e a figura passa
    /// para baixo — o padrão provado do Estado. Largo: figura à esquerda.
    /// </summary>
    private void LayoutRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = LayoutRoot.ActualWidth > 0 && LayoutRoot.ActualWidth < 760;
        LayoutRoot.ColumnDefinitions.Clear();
        LayoutRoot.RowDefinitions.Clear();
        if (compact)
        {
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition());
            LayoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            LayoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(MainPanel, 0);
            Grid.SetColumn(MainPanel, 0);
            Grid.SetRow(FigurePanel, 1);
            Grid.SetColumn(FigurePanel, 0);
            FigurePanel.Margin = new Thickness(0, 18, 0, 10);
            MainPanel.Margin = new Thickness(0);
        }
        else
        {
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            LayoutRoot.ColumnDefinitions.Add(new ColumnDefinition());
            LayoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(FigurePanel, 0);
            Grid.SetColumn(FigurePanel, 0);
            Grid.SetRow(MainPanel, 0);
            Grid.SetColumn(MainPanel, 2);
            FigurePanel.Margin = new Thickness(0);
            MainPanel.Margin = new Thickness(0);
        }
    }
}
