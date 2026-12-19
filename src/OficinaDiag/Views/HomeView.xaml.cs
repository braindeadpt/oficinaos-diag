using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace OficinaDiag.Views;

/// <summary>Ecrã inicial do redesenho — instruções simples, preparação real e estado da loja.</summary>
public partial class HomeView : UserControl
{
    private bool _iphone;
    private int _toolPercent;
    private string _toolLabel = "";
    private bool _toolReady;
    private string? _toolMissing;
    private string? _deviceLabel;
    private bool _deviceCanScan;
    private bool _operationRunning;

    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            L10n.Changed += ApplyStrings;
            ApplyStrings();
            StartPortPulse();
        };
        Unloaded += (_, _) => L10n.Changed -= ApplyStrings;
    }

    public event EventHandler? TodayRequested;
    public event EventHandler? CancelOperationRequested;
    public event EventHandler? ScanRequested;


    private void Home_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 880;
        ContentLayout.ColumnDefinitions.Clear();
        ContentLayout.RowDefinitions.Clear();
        FooterGrid.ColumnDefinitions.Clear();
        FooterGrid.RowDefinitions.Clear();

        if (narrow)
        {
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition());
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(PhonePanel, 0);
            Grid.SetColumn(PhonePanel, 0);
            Grid.SetRow(InstructionsPanel, 1);
            Grid.SetColumn(InstructionsPanel, 0);
            PhonePanel.Margin = new Thickness(0, 0, 0, 28);
            InstructionsPanel.Margin = new Thickness(0);

            FooterGrid.ColumnDefinitions.Add(new ColumnDefinition());
            FooterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            FooterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            FooterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(ToolPanel, 0);
            Grid.SetRow(ShopStatusText, 1);
            Grid.SetRow(TodayPanel, 2);
            Grid.SetColumn(ToolPanel, 0);
            Grid.SetColumn(ShopStatusText, 0);
            Grid.SetColumn(TodayPanel, 0);
            ShopStatusText.Margin = new Thickness(0, 7, 0, 0);
            TodayPanel.Margin = new Thickness(0, 4, 0, 0);
        }
        else
        {
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition());
            ContentLayout.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(PhonePanel, 0);
            Grid.SetColumn(PhonePanel, 0);
            Grid.SetRow(InstructionsPanel, 0);
            Grid.SetColumn(InstructionsPanel, 2);
            PhonePanel.Margin = new Thickness(0);
            InstructionsPanel.Margin = new Thickness(0);

            FooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 270 });
            FooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FooterGrid.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(ToolPanel, 0);
            Grid.SetRow(ShopStatusText, 0);
            Grid.SetRow(TodayPanel, 0);
            Grid.SetColumn(ToolPanel, 0);
            Grid.SetColumn(ShopStatusText, 1);
            Grid.SetColumn(TodayPanel, 2);
            ShopStatusText.Margin = new Thickness(24, 0, 0, 0);
            TodayPanel.Margin = new Thickness(24, 0, 0, 0);
        }
    }

    private void ApplyStrings()
    {
        TitleText.Text = L10n.T("home.title");
        SubtitleText.Text = L10n.T("home.subtitle");
        PhonePlaceholder.Text = _deviceLabel ?? L10n.T("home.phone.placeholder");
        ScanButton.Content = L10n.T("home.scan.action");
        AndroidTab.Content = L10n.T("home.tab.android");
        IphoneTab.Content = L10n.T("home.tab.iphone");
        HowToButton.Content = L10n.T("home.howto");
        TroubleButton.Content = L10n.T("home.trouble");
        TroubleTitle.Text = L10n.T("home.trouble.title");
        TroubleBody.Text = L10n.T("home.trouble.body");
        HowToTitle.Text = L10n.T("home.howto.title");
        TodayButton.Content = L10n.T("home.today.view");
        CancelOperationButton.Content = L10n.T("busy.cancel");
        ApplyPlatformSteps();
        AutomationProperties.SetName(AndroidTab, L10n.T("home.tab.android"));
        AutomationProperties.SetName(IphoneTab, L10n.T("home.tab.iphone"));
        AutomationProperties.SetName(HowToButton, L10n.T("home.howto"));
        AutomationProperties.SetName(TroubleButton, L10n.T("home.trouble"));
        AutomationProperties.SetName(ScanButton, L10n.T("home.scan.action"));
        AutomationProperties.SetName(ToolProgress, L10n.T("home.tools.preparing"));
        AutomationProperties.SetName(CancelOperationButton, L10n.T("busy.cancel"));
    }

    private void ApplyPlatformSteps()
    {
        var prefix = _iphone ? "home.step.iphone." : "home.step.android.";
        Step1Text.Text = L10n.T(prefix + "1");
        Step2Text.Text = L10n.T(prefix + "2");
        Step3Text.Text = L10n.T(prefix + "3");
        HowToBody.Text = L10n.T(_iphone ? "home.howto.iphone.body" : "home.howto.android.body");
        PaintTab(AndroidTab, !_iphone);
        PaintTab(IphoneTab, _iphone);
    }

    private static void PaintTab(Button button, bool active)
    {
        button.SetResourceReference(Control.BackgroundProperty, active ? "AccentSoftBrush" : "PanelBrush");
        button.SetResourceReference(Control.BorderBrushProperty, active ? "AccentTextBrush" : "LineBrush");
        button.SetResourceReference(Control.ForegroundProperty, active ? "AccentTextBrush" : "BodyDimBrush");
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void StartPortPulse()
    {
        // A porta é a única animação do ecrã: chama a atenção para onde o cabo
        // entra, sem movimento decorativo no resto da página.
        var animation = new DoubleAnimation(1, 0.25, new Duration(TimeSpan.FromSeconds(1.2)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        PortPulse.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    public void SetToolProgress(int percent, string label)
    {
        _toolPercent = Math.Clamp(percent, 0, 100);
        _toolLabel = label;
        _toolReady = false;
        _toolMissing = null;
        PaintToolProgress();
    }

    public void SetToolReady()
    {
        _toolReady = true;
        _toolMissing = null;
        PaintToolProgress();
    }

    public void SetToolMissing(string missing)
    {
        _toolReady = false;
        _toolMissing = missing;
        PaintToolProgress();
    }

    private void PaintToolProgress()
    {
        ToolProgress.IsIndeterminate = false;
        CancelOperationButton.Visibility = Visibility.Collapsed;
        if (_toolReady)
        {
            ToolStatusText.Text = L10n.T("home.tools.ready");
            ToolProgress.Value = 100;
            ToolProgress.Visibility = Visibility.Collapsed;
            ToolPercentText.Visibility = Visibility.Collapsed;
        }
        else if (_toolMissing is not null)
        {
            ToolStatusText.Text = L10n.F("home.tools.missing", _toolMissing);
            ToolProgress.Visibility = Visibility.Collapsed;
            ToolPercentText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ToolStatusText.Text = _toolLabel;
            ToolProgress.Value = _toolPercent;
            ToolProgress.Visibility = Visibility.Visible;
            ToolPercentText.Visibility = Visibility.Visible;
            ToolPercentText.Text = $"{_toolPercent} %";
        }
    }

    /// <summary>O aparelho ligado, quando existe — o desenho deixa de ser um placeholder mudo.</summary>
    public void SetDevice(string? label, bool canScan)
    {
        _deviceLabel = string.IsNullOrWhiteSpace(label) ? null : label;
        _deviceCanScan = canScan;
        PaintDevice();
    }

    private void PaintDevice()
    {
        PhonePlaceholder.Text = _deviceLabel ?? L10n.T("home.phone.placeholder");
        ScanButton.Visibility = _deviceLabel is not null && _deviceCanScan && !_operationRunning
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>Mostra uma operação real da bancada no rodapé, com cancelamento quando existe.</summary>
    public void SetOperation(bool running, string label, double? percent = null)
    {
        _operationRunning = running;
        PaintDevice();
        if (!running)
        {
            CancelOperationButton.IsEnabled = true;
            PaintToolProgress();
            return;
        }
        ToolStatusText.Text = label;
        ToolProgress.IsIndeterminate = percent is null;
        if (percent is { } value)
        {
            ToolProgress.Value = value;
            ToolPercentText.Text = $"{value:0} %";
            ToolPercentText.Visibility = Visibility.Visible;
        }
        else
        {
            ToolPercentText.Visibility = Visibility.Collapsed;
        }
        ToolProgress.Visibility = Visibility.Visible;
        CancelOperationButton.Visibility = Visibility.Visible;
    }

    /// <summary>Cancelamento pedido — o botão morre para não haver segundo clique no escuro.</summary>
    public void MarkOperationCancelling() => CancelOperationButton.IsEnabled = false;

    public void SetShop(bool paired, string? shopName, int diagnosticsToday)
    {
        ShopStatusText.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        TodayPanel.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        if (!paired) return;
        ShopStatusText.Text = string.IsNullOrWhiteSpace(shopName)
            ? L10n.T("home.shop.paired")
            : L10n.F("home.shop.connected", shopName);
        TodayText.Text = diagnosticsToday switch
        {
            0 => L10n.T("home.today.zero"),
            1 => L10n.T("home.today.one"),
            _ => L10n.F("home.today.many", diagnosticsToday),
        };
    }

    private void Android_Click(object sender, RoutedEventArgs e)
    {
        _iphone = false;
        ApplyPlatformSteps();
    }

    private void Iphone_Click(object sender, RoutedEventArgs e)
    {
        _iphone = true;
        ApplyPlatformSteps();
    }

    private void HowTo_Click(object sender, RoutedEventArgs e)
    {
        // «Como ativar» explica a ativação em si — não é o painel de
        // soluções do «não aparece». Um aberto de cada vez: os dois painéis
        // empilhados empurravam o passo 3 para fora do ecrã.
        var abrir = HowToPanel.Visibility != Visibility.Visible;
        HowToPanel.Visibility = abrir ? Visibility.Visible : Visibility.Collapsed;
        if (abrir) TroublePanel.Visibility = Visibility.Collapsed;
    }

    private void Trouble_Click(object sender, RoutedEventArgs e)
    {
        var abrir = TroublePanel.Visibility != Visibility.Visible;
        TroublePanel.Visibility = abrir ? Visibility.Visible : Visibility.Collapsed;
        if (abrir) HowToPanel.Visibility = Visibility.Collapsed;
    }

    private void Today_Click(object sender, RoutedEventArgs e) =>
        TodayRequested?.Invoke(this, EventArgs.Empty);

    private void Scan_Click(object sender, RoutedEventArgs e) =>
        ScanRequested?.Invoke(this, EventArgs.Empty);

    private void CancelOperation_Click(object sender, RoutedEventArgs e) =>
        CancelOperationRequested?.Invoke(this, EventArgs.Empty);
}
