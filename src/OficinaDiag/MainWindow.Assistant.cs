using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Ui;

namespace OficinaDiag;

/// <summary>
/// Assistente IA na janela: fixo ao lado quando há largura, aberto por cima do
/// conteúdo quando não há. As ações que propõe usam os caminhos de sempre, com
/// as mesmas confirmações; o assistente não ganha nenhum poder próprio.
/// </summary>
public partial class MainWindow
{
    private bool _assistantOpen;

    private void InitializeAssistant()
    {
        RedesignHeader.AssistantRequested += (_, _) =>
        {
            if (_assistantOpen) CloseAssistant();
            else OpenAssistant();
        };
        AssistantScreen.CloseRequested += (_, _) => CloseAssistant();
        AssistantScreen.AiRequested += (_, _) => Ai_Click(this, new RoutedEventArgs());
        AssistantScreen.AreaRequested += (_, area) =>
        {
            if (_busy || !LeaveInspection()) return;
            CloseAssistant();
            ShowRedesign();
            StateScreen.ShowArea(area);
        };
        AssistantScreen.ActionRequested += (_, action) => RunAssistantAction(action);
        StateScreen.AssistantRequested += (_, topic) =>
        {
            OpenAssistant();
            AssistantScreen.Ask(topic);
        };
        // O assistente acompanha os ecrãs do aparelho. Seguir a visibilidade
        // deles evita repetir a regra em cada sítio que troca de ecrã.
        foreach (var screen in new FrameworkElement[] { StateScreen, ResolverScreen, DeliveryScreen, InstallScreen, WorkbenchScreen, InteractiveHost })
            screen.IsVisibleChanged += (_, _) => LayoutAssistant();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_assistantOpen) return;
            e.Handled = true;
            CloseAssistant();
        };
    }

    private void RunAssistantAction(AssistantAction action)
    {
        if (_busy || _report is null || !LeaveInspection()) return;
        CloseAssistant();
        switch (action)
        {
            case AssistantAction.OpenResolver:
                ShowResolver();
                break;
            case AssistantAction.RunTests:
                if (CanUseDevice) Test_Click(TestButton, new RoutedEventArgs());
                else NotifyUser(L10n.T(_current is null ? "assistant.action.runtests.connect.explain" : "log.test.mismatch"));
                break;
            case AssistantAction.InspectExterior:
                ShowZoneChecklist();
                break;
            case AssistantAction.SaveReport:
                Export_Click(this, new RoutedEventArgs());
                break;
            case AssistantAction.AddScreenToQuote:
                KeepInQuote("screen");
                break;
            case AssistantAction.AddPortToQuote:
                KeepInQuote("port");
                break;
            case AssistantAction.AddBatteryToQuote:
                KeepInQuote("battery");
                break;
        }
    }

    /// <summary>
    /// O botão do ecrã Reparar alterna; o do assistente só promete juntar. Sem
    /// esta guarda, carregar duas vezes tirava a peça do orçamento.
    /// </summary>
    private void KeepInQuote(string hardwareKey)
    {
        if (_report!.Results.ContainsKey(ResolutionPlanner.QuoteKey(hardwareKey))) ShowResolver();
        else AddHardwareToQuote(hardwareKey);
    }

    private void SyncAssistantContext()
    {
        var canApply = CanUseDevice && _current?.Kind == DeviceKind.Android;
        // Ler outra vez o mesmo telemóvel não acaba a conversa; mudar de telemóvel, sim.
        if (_talk is { } talk && (_reportDeviceId is not null || !talk.Install)
            && !DeviceIds.Same(talk.DeviceId, _reportDeviceId)) CloseTalk();
        AssistantScreen.SetContext(_report, _report is null ? null : _statePresentation, canApply,
            MatchesReport && _current?.State == "ready",
            _profile == UserProfile.Particular);
        AssistantScreen.SetCoruja(_reportDeviceId is { } id ? _corujaFound.GetValueOrDefault(DeviceIds.Canonical(id) ?? id) : null);
        LayoutAssistant();
    }

    private void OpenAssistant()
    {
        if (ShellLayout.AssistantDocked(WorkArea.ActualWidth)) return;
        _assistantOpen = true;
        LayoutAssistant();
        Dispatcher.InvokeAsync(AssistantScreen.FocusQuestion, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseAssistant()
    {
        if (!_assistantOpen) return;
        // Numa conversa privada, esconder o painel deixava à vista a página que está por trás.
        if (AssistantScreen.IsPrivate) _agentStop?.Cancel();
        _assistantOpen = false;
        LayoutAssistant();
        RedesignHeader.FocusAssistantButton();
    }

    private void WorkArea_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutAssistant();

    private void AssistantScrim_Click(object sender, MouseButtonEventArgs e) => CloseAssistant();

    /// <summary>Na Bancada: as ferramentas à mão no lugar da conversa.</summary>
    private bool _manualTools;

    private void ShowManualTools(bool show)
    {
        _manualTools = show;
        LayoutAssistant();
        WorkbenchScreen.ScrollToTop();
    }

    private void ManualTools_Click(object sender, RoutedEventArgs e) => ShowManualTools(!_manualTools);

    private void LayoutAssistant()
    {
        var width = WorkArea.ActualWidth;
        // Com o agente a trabalhar fica sempre visível: é aqui que se responde e se para.
        var available = AssistantScreen.AgentActive || _report is not null && InteractiveHost.Visibility != Visibility.Visible
            && (StateScreen.Visibility == Visibility.Visible || ResolverScreen.Visibility == Visibility.Visible
                || DeliveryScreen.Visibility == Visibility.Visible || InstallScreen.Visibility == Visibility.Visible
                // Na Bancada pergunta-se na própria página; o painel entra com a conversa.
                || WorkbenchScreen.Visibility == Visibility.Visible && AssistantScreen.HasTalk);
        var docked = ShellLayout.AssistantDocked(width);
        var bench = WorkbenchScreen.Visibility == Visibility.Visible && InteractiveHost.Visibility != Visibility.Visible;
        var page = bench && available && (!_manualTools || AssistantScreen.AgentActive);
        if (docked || !available || bench) _assistantOpen = false;
        WorkbenchHeader.Visibility = bench ? Visibility.Visible : Visibility.Collapsed;
        ManualTools.Visibility = bench && !page && _manualTools ? Visibility.Visible : Visibility.Collapsed;
        WorkbenchAsk.Visibility = bench && !page && !_manualTools ? Visibility.Visible : Visibility.Collapsed;
        WorkbenchPage.VerticalAlignment = _manualTools ? VerticalAlignment.Top : VerticalAlignment.Center;
        ManualToolsButton.Content = L10n.T(_manualTools ? "workbench.ask.back" : "tools.manual");
        AssistantScreen.HorizontalAlignment = page ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        AssistantScreen.Wide = page;
        if (bench)
        {
            // Na Bancada a conversa é a página, e não uma coluna ao lado dela.
            AssistantScreen.Width = double.NaN;
            AssistantScreen.ShowClose = false;
            Grid.SetColumn(AssistantScreen, 0);
            Grid.SetColumnSpan(AssistantScreen, 2);
            KeyboardNavigation.SetTabNavigation(AssistantScreen, KeyboardNavigationMode.Continue);
            AssistantScreen.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
            AssistantScrim.Visibility = Visibility.Collapsed;
            RedesignHeader.AssistantAvailable = false;
            return;
        }

        AssistantScreen.Width = ShellLayout.AssistantWidth(width);
        AssistantScreen.ShowClose = !docked;
        Grid.SetColumn(AssistantScreen, docked ? 1 : 0);
        Grid.SetColumnSpan(AssistantScreen, docked ? 1 : 2);
        KeyboardNavigation.SetTabNavigation(AssistantScreen,
            docked ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.Cycle);
        AssistantScreen.Visibility = available && (docked || _assistantOpen) ? Visibility.Visible : Visibility.Collapsed;
        AssistantScrim.Visibility = _assistantOpen ? Visibility.Visible : Visibility.Collapsed;
        RedesignHeader.AssistantAvailable = available && !docked;
    }

    /// <summary>Carga e temperatura do momento da leitura, só quando o relatório as tem.</summary>
    private static string DeviceReadingText(DeviceReport report)
    {
        string? Value(params string[] keys) => keys
            .Select(k => DeviceAreasPresenter.ValueOf(report, k))
            .FirstOrDefault(v => v is not null);
        var parts = new List<string>();
        if (Value("battery.level") is { } level) parts.Add(L10n.F("nav.reading.charge", level));
        if (Value("battery.temp", "battery.temperature") is { } temperature)
            parts.Add(L10n.F("nav.reading.temperature", temperature));
        return string.Join("    ", parts);
    }
}
