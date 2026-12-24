using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag.Views;

/// <summary>
/// «O telemóvel não liga»: ouve o cabo enquanto está à vista e guia a entrada nos
/// modos de serviço. Só lê o que o Windows diz; não envia nada ao telemóvel.
/// </summary>
public partial class NoPowerView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CableListener _listener = new();
    private string? _guide;
    private bool _technician;
    private bool _reading;
    private int _session;

    public NoPowerView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => _ = ListenAsync();
        Loaded += (_, _) =>
        {
            L10n.Changed -= Paint;
            L10n.Changed += Paint;
        };
        Unloaded += (_, _) =>
        {
            L10n.Changed -= Paint;
            _timer.Stop();
        };
    }

    public event EventHandler? CloseRequested;

    /// <summary>O que se ouviu ou o guia aberto mudou: o desenho ao lado acompanha.</summary>
    internal event EventHandler? Changed;

    internal CableHeard Heard { get; private set; } = new(CableSignal.Silent);

    internal bool IphoneGuide => _guide is { } guide && NoPowerPresenter.IsIphone(guide);

    /// <summary>Estado que a deteção normal já conhece.</summary>
    internal string? DetectedState { get; set; }

    /// <summary>De onde vem a lista USB; as capturas trocam-na por casos fixos.</summary>
    internal Func<IReadOnlyList<UsbPresence>?> Source { get; set; } = UsbPresence.Read;

    /// <summary>Começa a ouvir do zero: o que já está ligado passa a ser o ponto de partida.</summary>
    internal void Start()
    {
        _session++;
        _reading = false;
        _listener = new CableListener();
        _guide = null;
        Heard = new(CableSignal.Silent);
        Paint();
        FocusBack();
        _ = ListenAsync();
    }

    /// <summary>O botão carregado desapareceu: quem usa o teclado continua daqui.</summary>
    private void FocusBack()
    {
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) BackButton.Focus();
    }

    internal void SetTechnician(bool technician)
    {
        if (technician == _technician) return;
        _technician = technician;
        // O guia aberto pode ser só do perfil Técnico.
        if (_guide is { } guide && !NoPowerPresenter.Guides(technician).Contains(guide)) _guide = null;
        Paint();
    }

    internal void ShowGuide(string? guide)
    {
        _guide = guide;
        Paint();
        BringIntoView(new Rect(0, 0, 1, 1));
        FocusBack();
    }

    private void NoPower_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) _timer.Start();
        else _timer.Stop();
    }

    internal async Task ListenAsync()
    {
        // Uma leitura de cada vez: num PC lento pode demorar mais do que o intervalo.
        if (_reading) return;
        _reading = true;
        var session = _session;
        var source = Source;
        IReadOnlyList<UsbPresence>? now;
        try { now = await Task.Run(source); }
        catch (Exception ex)
        {
            // Sem a biblioteca do WMI, a falha acontece antes do try de Read: fica «não se
            // conseguiu ler» e volta a tentar, em vez de uma página parada.
            if (Heard.Signal != CableSignal.Unreadable) Log.AppLog.Exception("NoPowerView.Listen", ex);
            now = null;
        }
        if (session != _session) return;
        _reading = false;
        var heard = _listener.Observe(now, DetectedState, DateTimeOffset.UtcNow);
        if (heard == Heard) return;
        Heard = heard;
        Paint();
    }

    private void Paint()
    {
        if (_guide is { } guide) PaintGuide(guide);
        else PaintHeard();
        AutomationProperties.SetName(BackButton, (string)BackButton.Content);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void PaintHeard()
    {
        var finding = NoPowerPresenter.Describe(Heard);
        BackButton.Content = L10n.T("nopower.back");
        TitleText.Text = L10n.T("nopower.title");
        IntroText.Text = L10n.T("nopower.intro");
        HeardGlyph.Status = finding.Glyph;
        HeardTitle.Text = finding.Title;
        HeardBody.Text = finding.Body;
        HeardBody.Visibility = Visibility.Visible;
        HeardGuideButton.Content = L10n.T("nopower.heard.mode.exit");
        // Os modos de bancada só têm guia no perfil Técnico.
        HeardGuideButton.Visibility = Show(finding.Guide is { } mode && NoPowerPresenter.Guides(_technician).Contains(mode));
        StepsTitle.Text = L10n.T("nopower.steps");
        StepsTitle.Visibility = Show(finding.Steps.Count > 0);
        FillSteps(StepsList, finding.Steps);
        ExitPanel.Visibility = Visibility.Collapsed;
        CareCard.Visibility = Visibility.Collapsed;
        GuidesPanel.Visibility = Visibility.Visible;
        GuidesTitle.Text = L10n.T("nopower.guides");
        FillGuides();
    }

    private void PaintGuide(string mode)
    {
        var guide = NoPowerPresenter.Guide(mode, Heard);
        BackButton.Content = L10n.T("nopower.guide.back");
        TitleText.Text = guide.Title;
        IntroText.Text = guide.Purpose;
        HeardGlyph.Status = guide.Confirmed ? "pass" : "info";
        HeardTitle.Text = guide.Status;
        HeardBody.Visibility = Visibility.Collapsed;
        HeardGuideButton.Visibility = Visibility.Collapsed;
        // Já lá está: entrar deixa de interessar, falta saber como se sai.
        StepsTitle.Text = L10n.T("nopower.guide.enter");
        StepsTitle.Visibility = Show(!guide.Confirmed);
        FillSteps(StepsList, guide.Confirmed ? [] : guide.Enter);
        ExitPanel.Visibility = Visibility.Visible;
        ExitTitle.Text = L10n.T("nopower.guide.exit");
        FillSteps(ExitList, guide.Exit, numbered: false);
        CareCard.Visibility = Show(guide.Care.Length > 0);
        CareText.Text = guide.Care;
        GuidesPanel.Visibility = Visibility.Collapsed;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void FillGuides()
    {
        GuideButtons.Children.Clear();
        foreach (var mode in NoPowerPresenter.Guides(_technician))
        {
            var button = new Button { Content = NoPowerPresenter.ModeName(mode), Tag = mode, Margin = new Thickness(0, 0, 8, 8) };
            button.SetResourceReference(StyleProperty, "HomeTab");
            AutomationProperties.SetName(button, (string)button.Content);
            button.Click += (_, _) => ShowGuide(mode);
            GuideButtons.Children.Add(button);
        }
    }

    private static void FillSteps(Panel list, IReadOnlyList<string> steps, bool numbered = true)
    {
        list.Children.Clear();
        for (var i = 0; i < steps.Count; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (numbered)
            {
                var number = new TextBlock { Text = $"{i + 1}.", Width = 24, FontSize = 14, LineHeight = 21, FontWeight = FontWeights.Bold };
                number.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
                row.Children.Add(number);
            }
            var text = new TextBlock { Text = steps[i], FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
            row.Children.Add(text);
            list.Children.Add(row);
        }
    }

    private void HeardGuide_Click(object sender, RoutedEventArgs e) => ShowGuide(Heard.Mode);

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_guide is null) CloseRequested?.Invoke(this, EventArgs.Empty);
        else ShowGuide(null);
    }
}
