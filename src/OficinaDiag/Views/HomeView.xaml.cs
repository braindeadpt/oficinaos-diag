using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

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
    private DeviceKind? _kind;
    private string? _deviceState;
    private string _suffix = "";
    private bool _showGuide;
    private bool _technical;
    private bool _retryInBar;
    private bool _operationRunning;
    private double? _operationPercent;
    private ScanProgressSnapshot? _scanSnapshot;
    private readonly DispatcherTimer _usbTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _usbReading;
    private bool _usbFailed;
    private string? _usbCandidate;

    public HomeView()
    {
        InitializeComponent();
        PhonePanel.SizeChanged += (_, _) => Cable.AlignTo(PreviewPhone);
        PhoneViewport.SizeChanged += (_, _) => Cable.AlignTo(PreviewPhone);
        Loaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            L10n.Changed += ApplyStrings;
            ApplyStrings();
            ApplyResponsiveLayout();
        };
        Unloaded += (_, _) =>
        {
            L10n.Changed -= ApplyStrings;
            _usbTimer.Stop();
        };
        _usbTimer.Tick += (_, _) => _ = ListenUsbAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _usbTimer.Start();
            else _usbTimer.Stop();
        };
        NoPowerPanel.CloseRequested += (_, _) => CloseNoPower();
        NoPowerPanel.Changed += (_, _) => PaintDevice();
    }

    public event EventHandler? TodayRequested;
    public event EventHandler? CancelOperationRequested;
    public event EventHandler? ScanRequested;
    public event EventHandler? ScanSkipRequested;
    public event EventHandler? ScanRetryRequested;
    public event EventHandler? ScanErrorSkipRequested;


    /// <summary>De onde vem a lista USB; as capturas trocam-na por casos fixos.</summary>
    internal Func<IReadOnlyList<UsbPresence>?> UsbSource { get; set; } = UsbPresence.Read;

    /// <summary>Telemóvel que o Windows já vê, mas a que falta a depuração USB.</summary>
    internal string? SeenWithoutDebugging { get; private set; }

    private bool WaitingForPhone => _deviceLabel is null && !_operationRunning && _scanSnapshot is null && !NoPowerOpen;

    internal async Task ListenUsbAsync()
    {
        // Uma leitura de cada vez: num PC lento pode demorar mais do que o intervalo.
        if (_usbReading || !WaitingForPhone || Window.GetWindow(this)?.WindowState == WindowState.Minimized) return;
        IReadOnlyList<UsbPresence>? now = null;
        _usbReading = true;
        try
        {
            now = await Task.Run(UsbSource);
            _usbFailed = false;
        }
        catch (Exception ex)
        {
            if (!_usbFailed) Log.AppLog.Exception("HomeView.ListenUsb", ex);
            _usbFailed = true;
        }
        finally { _usbReading = false; }
        // Não se conseguiu ler, ou a página já não espera: fica o que se sabia.
        if (now is null || !WaitingForPhone) return;

        // Ao ligar o cabo, os ficheiros aparecem antes da depuração: só conta à segunda leitura igual.
        var seen = UsbPresence.AndroidWithoutDebugging(now);
        var confirmed = seen == _usbCandidate;
        _usbCandidate = seen;
        if (!confirmed || seen == SeenWithoutDebugging) return;
        SeenWithoutDebugging = seen;
        // Quem escolheu iPhone não é tirado de lá.
        if (seen is not null && !_iphone)
        {
            HowToPanel.Visibility = Visibility.Visible;
            TroublePanel.Visibility = Visibility.Collapsed;
        }
        PaintTitle();
    }

    private void PaintTitle()
    {
        var detected = _deviceLabel is not null;
        var ready = detected && _deviceState == "ready";
        var authorize = detected && _deviceState == "unauthorized";
        var guide = !detected || _showGuide;
        ConnectionLine.Visibility = detected && _scanSnapshot is null ? Visibility.Visible : Visibility.Collapsed;
        ConnectionHelp.Content = L10n.T(_showGuide ? "btn.close" : "connection.help");
        ConnectionHelp.Visibility = detected && !_operationRunning && _scanSnapshot is null ? Visibility.Visible : Visibility.Collapsed;
        PlatformTabs.Visibility = StepsPanel.Visibility = TroubleButton.Visibility = NoPowerButton.Visibility =
            guide && _scanSnapshot is null ? Visibility.Visible : Visibility.Collapsed;
        if (!guide) HowToPanel.Visibility = TroublePanel.Visibility = Visibility.Collapsed;
        if (detected)
        {
            var brush = ready ? "SuccessTextBrush" : "WarningTextBrush";
            ConnectionDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            ConnectionText.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var statusKey = ready ? (_operationRunning ? "connection.active" : "connection.ready")
                : authorize ? "connection.waiting" : "connection.detected";
            ConnectionText.Text = L10n.T(statusKey)
                + (_suffix.Length == 0 ? "" : "   " + _suffix);
            TitleText.Text = authorize ? L10n.T("connection.allow") : _deviceLabel;
            SubtitleText.Text = ready ? L10n.T(_technical ? "connection.readyTech" : "connection.readyHint")
                : authorize ? L10n.T(_kind == DeviceKind.Ios ? "connection.trust" : "connection.unlock")
                : L10n.T("connection.unavailable");
            return;
        }
        var seen = _deviceLabel is null && !_iphone ? SeenWithoutDebugging : null;
        TitleText.Text = seen is null ? L10n.T("home.title") : L10n.F("home.seen.title", seen);
        SubtitleText.Text = L10n.T(seen is null ? "home.subtitle" : "home.seen.subtitle");
    }

    private void ConnectionHelp_Click(object sender, RoutedEventArgs e)
    {
        _showGuide = !_showGuide;
        PaintTitle();
    }

    internal void SetRecoveryAction(bool inBar)
    {
        if (_retryInBar == inBar) return;
        _retryInBar = inBar;
        PaintDevice();
    }

    private void Home_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    /// <summary>O conteúdo ocupa a altura visível, para o cabo chegar ao fundo.</summary>
    private void ContentScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var visible = Math.Max(0, e.NewSize.Height - ContentLayout.Margin.Top - ContentLayout.Margin.Bottom);
        ContentLayout.MinHeight = visible;
        // Em janelas baixas o telemóvel encolhe para a ficha do cabo continuar à vista.
        PhoneViewport.Height = Math.Clamp(visible - 96, 250, 380);
    }

    /// <summary>Onde está o telemóvel desenhado, para ele viajar até ao resumo; vazio se não se vê.</summary>
    public Rect PhoneBounds(Visual relativeTo) => PhoneViewport.IsVisible && PhoneViewport.ActualWidth > 0
        ? PhoneViewport.TransformToVisual(relativeTo).TransformBounds(new Rect(PhoneViewport.RenderSize))
        : Rect.Empty;

    private void ApplyResponsiveLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 880;
        ContentLayout.ColumnDefinitions.Clear();
        ContentLayout.RowDefinitions.Clear();
        FooterGrid.ColumnDefinitions.Clear();
        FooterGrid.RowDefinitions.Clear();

        PhonePanel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        if (narrow)
        {
            ContentLayout.ColumnDefinitions.Add(new ColumnDefinition());
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(PhonePanel, 0);
            Grid.SetColumn(PhonePanel, 0);
            Grid.SetRow(InstructionsPanel, 1);
            Grid.SetColumn(InstructionsPanel, 0);
            Grid.SetRow(NoPowerPanel, 1);
            Grid.SetColumn(NoPowerPanel, 0);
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
            Grid.SetRow(NoPowerPanel, 0);
            Grid.SetColumn(NoPowerPanel, 2);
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
        PaintDevice();
        ScanButton.Content = L10n.T("home.scan.action");
        AndroidTab.Content = L10n.T("home.tab.android");
        IphoneTab.Content = L10n.T("home.tab.iphone");
        HowToButton.Content = L10n.T("home.howto");
        TroubleButton.Content = L10n.T("home.trouble");
        NoPowerButton.Content = L10n.T("home.nopower");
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
        AutomationProperties.SetName(NoPowerButton, L10n.T("home.nopower"));
        AutomationProperties.SetName(ScanButton, L10n.T("home.scan.action"));
        AutomationProperties.SetName(ToolProgress, L10n.T("home.tools.preparing"));
        AutomationProperties.SetName(CancelOperationButton, L10n.T("busy.cancel"));
        if (_scanSnapshot is not null) PaintScanProgress(_scanSnapshot);
    }

    private void ApplyPlatformSteps()
    {
        PaintTitle();
        if (!NoPowerOpen) PreviewPhone.DeviceFamily = (_kind == DeviceKind.Ios || _kind is null && _iphone) ? "iphone" : "holepunch";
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
        ToolStatusText.SetResourceReference(TextBlock.ForegroundProperty, _toolMissing is null ? "DimBrush" : "WarningTextBrush");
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
    public void SetDevice(string? label, bool canScan, string? state = null, DeviceKind? kind = null, string? id = null)
    {
        var suffix = DeviceCaption.ShortId(id);
        if (_deviceLabel != label || _suffix != suffix || _deviceState != state)
        {
            _showGuide = false;
            if (kind is not null) _iphone = kind == DeviceKind.Ios;
        }
        _kind = kind;
        _suffix = suffix;
        _deviceState = state ?? (canScan ? "ready" : null);
        NoPowerPanel.DetectedState = state;
        _deviceLabel = string.IsNullOrWhiteSpace(label) ? null : label;
        _deviceCanScan = canScan;
        // Já foi detetado: se voltar a faltar a depuração, conta como novo.
        if (_deviceLabel is not null) SeenWithoutDebugging = _usbCandidate = null;
        ApplyPlatformSteps();
        PaintDevice();
    }

    private void PaintDevice()
    {
        if (NoPowerOpen)
        {
            PaintNoPower();
            return;
        }
        PreviewPhone.DeviceFamily = (_kind == DeviceKind.Ios || _kind is null && _iphone) ? "iphone" : "holepunch";
        var scan = _scanSnapshot;
        var connected = _operationRunning || scan is not null || _deviceLabel is not null;
        // Erro ou silêncio prolongado: a luz e as ondas param, e vê-se logo.
        var receiving = scan is null ? _operationRunning : scan.Error is null && !scan.StillWorking;
        PreviewPhone.ShowConnection(connected, _operationRunning || scan is not null, receiving,
            scan?.DeviceName ?? _deviceLabel ?? L10n.T("home.phone.placeholder"),
            scan is null ? _operationPercent : scan.Percent);
        Cable.SetConnected(connected);
        Cable.SetReading(scan is not null && receiving);
        ScanButton.Visibility = _deviceLabel is not null && _deviceCanScan && !_retryInBar && !_operationRunning && _scanSnapshot is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>Mostra uma operação real da bancada no rodapé, com cancelamento quando existe.</summary>
    public void SetOperation(bool running, string label, double? percent = null)
    {
        _operationRunning = running;
        _operationPercent = running ? percent : null;
        if (_scanSnapshot is null) PaintTitle();
        PaintDevice();
        if (!running)
        {
            CancelOperationButton.IsEnabled = true;
            PaintToolProgress();
            return;
        }
        ToolStatusText.Text = label;
        ToolProgress.IsIndeterminate = percent is null && Motion.On;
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

    /// <summary>O conteúdo principal passa a «a ler» — as instruções de ligação nunca ficam visíveis durante o scan.</summary>
    public void ShowScanProgress(ScanProgressSnapshot snapshot)
    {
        _scanSnapshot = snapshot;
        CloseNoPower();
        ConnectionLine.Visibility = ConnectionHelp.Visibility = Visibility.Collapsed;
        PlatformTabs.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Collapsed;
        SubtitleText.Visibility = Visibility.Collapsed;
        ScanButton.Visibility = Visibility.Collapsed;
        AndroidTab.Visibility = Visibility.Collapsed;
        IphoneTab.Visibility = Visibility.Collapsed;
        StepsPanel.Visibility = Visibility.Collapsed;
        HowToButton.Visibility = Visibility.Collapsed;
        TroubleButton.Visibility = Visibility.Collapsed;
        NoPowerButton.Visibility = Visibility.Collapsed;
        HowToPanel.Visibility = Visibility.Collapsed;
        TroublePanel.Visibility = Visibility.Collapsed;
        ScanPanel.Visibility = Visibility.Visible;
        PaintScanProgress(snapshot);
    }

    public void UpdateScanProgress(ScanProgressSnapshot snapshot)
    {
        if (_scanSnapshot is null)
        {
            ShowScanProgress(snapshot);
            return;
        }
        _scanSnapshot = snapshot;
        PaintScanProgress(snapshot);
    }

    public void HideScanProgress()
    {
        _scanSnapshot = null;
        ReadingProgress.IsIndeterminate = false;
        ScanStepListPanel.Children.Clear();
        _paintedSteps = null;
        PlatformTabs.Visibility = Visibility.Visible;
        ScanPanel.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        SubtitleText.Visibility = Visibility.Visible;
        AndroidTab.Visibility = Visibility.Visible;
        IphoneTab.Visibility = Visibility.Visible;
        StepsPanel.Visibility = Visibility.Visible;
        HowToButton.Visibility = Visibility.Visible;
        TroubleButton.Visibility = Visibility.Visible;
        NoPowerButton.Visibility = Visibility.Visible;
        PaintTitle();
        PaintDevice();
    }

    private static string ScanDuration(TimeSpan value)
    {
        var totalSeconds = Math.Max(0, (int)value.TotalSeconds);
        return totalSeconds < 60
            ? $"{totalSeconds} s"
            : $"{totalSeconds / 60} min {totalSeconds % 60:00} s";
    }

    private static string ScanMegaBytes(long bytes) =>
        (bytes / 1024.0 / 1024.0).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);

    private (string Text, ScanStepVisualState State)[]? _paintedSteps;

    private void PaintSteps(ScanProgressSnapshot snapshot)
    {
        var rows = snapshot.Steps.Select(step =>
        {
            var name = L10n.T(step.LabelKey);
            return (Text: name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..], step.State);
        }).ToArray();
        // O relógio atualiza a cada segundo. Manter as linhas evita reiniciar
        // a animação do passo ativo e não volta a anunciar a lista inteira.
        if (_paintedSteps is not null && rows.SequenceEqual(_paintedSteps)) return;
        _paintedSteps = rows;
        ScanStepListPanel.Children.Clear();
        foreach (var (name, state) in rows)
        {
            var active = state == ScanStepVisualState.Running;
            var (path, brush) = state switch
            {
                ScanStepVisualState.Done => ("M3,9 L7,13 L15,4", "SuccessTextBrush"),
                ScanStepVisualState.Running => ("M9,2 A7,7 0 1 1 2,9", "AccentTextBrush"),
                ScanStepVisualState.Skipped => ("M3,9 H15", "DimBrush"),
                ScanStepVisualState.Error => ("M9,2 A7,7 0 1 1 8.99,2 M9,5.5 V9.5 M9,12.5 V12.6", "FailBrush"),
                _ => ("M9,3 A6,6 0 1 1 8.99,3", "FaintBrush")
            };
            var icon = new System.Windows.Shapes.Path
            {
                Width = 18, Height = 18, Data = Geometry.Parse(path),
                StrokeThickness = state == ScanStepVisualState.Pending ? 1.3 : 2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0), RenderTransformOrigin = new Point(.5, .5)
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brush);
            if (active && Motion.On)
            {
                var rotation = new RotateTransform();
                icon.RenderTransform = rotation;
                rotation.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            var row = new DockPanel { MinHeight = 29 };
            row.Children.Add(icon);
            var label = new TextBlock
            {
                Text = name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                FontWeight = active || state == ScanStepVisualState.Error ? FontWeights.SemiBold : FontWeights.Normal
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentTextBrush"
                : state == ScanStepVisualState.Pending ? "DimBrush" : "FgBrush");
            row.Children.Add(label);
            ScanStepListPanel.Children.Add(row);
        }
    }

    private void PaintScanProgress(ScanProgressSnapshot snapshot)
    {
        ScanTitleText.Text = L10n.F("ux6.reading", snapshot.DeviceName);
        ReadingProgress.IsIndeterminate = false;
        ScanStepNumberText.Text = L10n.F("connection.step", snapshot.CurrentStepNumber, snapshot.Steps.Count);
        ReadingProgress.Value = snapshot.ProgressBarValue;
        AutomationProperties.SetName(ReadingProgress, ScanTitleText.Text + " " + ScanStepNumberText.Text);
        ScanSubtitleText.Text = L10n.T("scan.reading.subtitle");
        ScanElapsedText.Text = L10n.F("scan.elapsed", ScanDuration(snapshot.Elapsed));
        ScanEstimateText.Text = snapshot.Remaining is { } remaining
            ? L10n.F("connection.remaining", ScanDuration(TimeSpan.FromSeconds(5 * Math.Ceiling(remaining.TotalSeconds / 5)))) : "";
        ScanRetryButton.Content = L10n.T("scan.retry");
        ScanErrorSkipButton.Content = L10n.T("scan.skip");
        ScanSkipButton.Content = L10n.T("scan.skip");
        ScanErrorTitle.Text = L10n.T("scan.error.title");
        PaintDevice();

        PaintSteps(snapshot);
        if ((snapshot.StillWorking || snapshot.ExceededEstimate) && snapshot.Error is null)
        {
            ScanSubphaseText.Text = L10n.T(snapshot.ExceededEstimate ? "connection.longer" : "ux6.still");
            ScanBytesText.Text = "";
        }
        else if (snapshot.SubphaseKey is { } subphase)
        {
            if (subphase == "receiving" && snapshot.BytesReceived is { } received)
            {
                ScanSubphaseText.Text = L10n.F("scan.subphase.receiving.bytes",
                    ScanMegaBytes(received), ScanMegaBytes(snapshot.BytesEstimated ?? received));
                ScanBytesText.Text = "";
            }
            else
            {
                ScanSubphaseText.Text = L10n.T("scan.subphase." + subphase);
                ScanBytesText.Text = snapshot.BytesReceived is { } bytes
                    ? $"{ScanMegaBytes(bytes)} MB"
                    : "";
            }
        }
        else
        {
            ScanSubphaseText.Text = "";
            ScanBytesText.Text = "";
        }

        ScanSubphaseText.Visibility = string.IsNullOrEmpty(ScanSubphaseText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ScanBytesText.Visibility = string.IsNullOrEmpty(ScanBytesText.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (snapshot.Error is { } error)
        {
            var key = "scan.error." + error;
            var text = L10n.T(key);
            if (text == key) text = L10n.T("scan.error.unknown");
            ScanErrorText.Text = text;
            ScanErrorPanel.Visibility = Visibility.Visible;
            ScanSkipButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            ScanErrorPanel.Visibility = Visibility.Collapsed;
            ScanSkipButton.Visibility = snapshot.CurrentStepId is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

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

    private bool NoPowerOpen => NoPowerPanel.Visibility == Visibility.Visible;

    private void NoPower_Click(object sender, RoutedEventArgs e) => OpenNoPower();

    /// <summary>Página «O telemóvel não liga», no lugar das instruções e ao lado do mesmo desenho.</summary>
    internal void OpenNoPower()
    {
        InstructionsPanel.Visibility = Visibility.Collapsed;
        NoPowerPanel.Visibility = Visibility.Visible;
        NoPowerPanel.Start();
        ContentScroll.ScrollToTop();
    }

    private void CloseNoPower()
    {
        if (!NoPowerOpen) return;
        NoPowerPanel.Visibility = Visibility.Collapsed;
        InstructionsPanel.Visibility = Visibility.Visible;
        PaintDevice();
        ContentScroll.ScrollToTop();
    }

    /// <summary>O perfil Técnico vê também os modos de bancada.</summary>
    internal void SetTechnician(bool technician)
    {
        _technical = technician;
        NoPowerPanel.SetTechnician(technician);
        PaintTitle();
    }

    /// <summary>A ficha só encaixa quando o computador ouviu alguma coisa; o ecrã só acorda se o telemóvel respondeu.</summary>
    private void PaintNoPower()
    {
        var heard = NoPowerPanel.Heard;
        PreviewPhone.DeviceFamily = NoPowerPanel.IphoneGuide || (heard.Mode is { } heardMode && NoPowerPresenter.IsIphone(heardMode)) ? "iphone" : "holepunch";
        Cable.SetReading(false);
        Cable.SetConnected(heard.Signal is CableSignal.Fault or CableSignal.Mode or CableSignal.Phone or CableSignal.Other);
        PreviewPhone.ShowConnection(heard.Signal is CableSignal.Mode or CableSignal.Phone, false, false,
            heard.Mode is { } mode ? NoPowerPresenter.ModeName(mode) : L10n.T("nopower.phone"));
    }

    private void Today_Click(object sender, RoutedEventArgs e) =>
        TodayRequested?.Invoke(this, EventArgs.Empty);

    private void Scan_Click(object sender, RoutedEventArgs e) =>
        ScanRequested?.Invoke(this, EventArgs.Empty);

    private void ScanSkip_Click(object sender, RoutedEventArgs e) =>
        ScanSkipRequested?.Invoke(this, EventArgs.Empty);

    private void ScanRetry_Click(object sender, RoutedEventArgs e) =>
        ScanRetryRequested?.Invoke(this, EventArgs.Empty);

    private void ScanErrorSkip_Click(object sender, RoutedEventArgs e) =>
        ScanErrorSkipRequested?.Invoke(this, EventArgs.Empty);

    private void CancelOperation_Click(object sender, RoutedEventArgs e) =>
        CancelOperationRequested?.Invoke(this, EventArgs.Empty);
}
