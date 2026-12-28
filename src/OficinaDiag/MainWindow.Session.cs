using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Views;

namespace OficinaDiag;

public partial class MainWindow
{
    private DeviceReport? _reference;
    private DeviceReport? _verifyReport;
    private CustomerWindow? _customerView;
    private Window? _phoneQr;
    private string? _notice;
    private Action? _sessionAction;
    private readonly Dictionary<string, string> _questionDrafts = new(StringComparer.Ordinal);
    private int _questionSessionGeneration;

    private void ReplaceQuestion(string text)
    {
        // Nem Ctrl+Z deve recuperar o texto do cliente anterior.
        var undo = WorkbenchQuestion.IsUndoEnabled;
        WorkbenchQuestion.IsUndoEnabled = false;
        WorkbenchQuestion.Text = text;
        WorkbenchQuestion.IsUndoEnabled = undo;
    }

    private void ChangeQuestionDevice(string? previous, string? next)
    {
        var oldKey = DeviceIds.Canonical(previous);
        var newKey = DeviceIds.Canonical(next);
        if (oldKey == newKey) return;
        if (oldKey is not null)
        {
            if (WorkbenchQuestion.Text.Length == 0) _questionDrafts.Remove(oldKey);
            else _questionDrafts[oldKey] = WorkbenchQuestion.Text;
        }
        ReplaceQuestion(newKey is not null ? _questionDrafts.GetValueOrDefault(newKey) ?? "" : "");
    }

    private void RestoreQuestion(string question, string? owner, int generation)
    {
        if (generation != _questionSessionGeneration) return;
        var key = DeviceIds.Canonical(owner);
        if (DeviceIds.Same(owner, _current?.Id))
        {
            if (WorkbenchQuestion.Text.Length == 0) WorkbenchQuestion.Text = question;
        }
        else if (key is not null && !_questionDrafts.ContainsKey(key)) _questionDrafts[key] = question;
    }
    private bool MatchesReport => _report is not null && _current is not null &&
        DeviceIds.Same(_reportDeviceId, _current.Id);
    private bool CanUseDevice => !_busy && MatchesReport && _current?.State == "ready";

    private void NotifyUser(string message)
    {
        Log(message);
        _notice = message;
        UpdateSessionBar();
    }

    private void UpdateSessionBar()
    {
        if (SessionBar is null) return;
        RedesignNav.DeviceStatus = ConnectedText();
        var live = _current?.State == "ready" && (_report is null || MatchesReport);
        StateScreen.ScanCapable = !_busy && (_current is null || live);
        var source = _report is null ? _current?.Id : _reportDeviceId ?? _report.Device.Serial;
        RedesignNav.SetIdentity(DeviceCaption.ShortId(source), _report is not null, live);
        if (_report is null) RedesignNav.DeviceName = _current?.Label ?? "";
        AutomationProperties.SetName(DeviceSelector, L10n.T("connection.active"));
        SessionWarning.Visibility = SessionHeading.Visibility = Visibility.Collapsed;
        SessionBar.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        SessionCommand.Tag = null;
        _sessionAction = null;
        StateScreen.SetSessionPriority(false);
        HomeScreen.SetRecoveryAction(false);
        void Prioritize(string? heading = null)
        {
            SessionBar.SetResourceReference(Border.BackgroundProperty, "WarnSoftBrush");
            SessionWarning.Visibility = Visibility.Visible;
            SessionHeading.Text = heading ?? "";
            SessionHeading.Visibility = heading is null ? Visibility.Collapsed : Visibility.Visible;
            SessionCommand.Tag = "ativo";
            StateScreen.SetSessionPriority(true);
        }
        void Show(string message, string? action = null, Action? execute = null)
        {
            SessionText.Text = message;
            SessionBar.Visibility = Visibility.Visible;
            SessionCommand.Content = action;
            SessionCommand.Visibility = execute is null ? Visibility.Collapsed : Visibility.Visible;
            _sessionAction = execute;
        }
        if (_opCts is not null)
        {
            // O rodapé do Início e a barra partilhada já apresentam o progresso e o cancelamento.
            SessionBar.Visibility = Visibility.Collapsed;
            _sessionAction = null;
            return;
        }
        // A identidade tem precedência sobre as notificações. Na Bancada, a
        // resposta de uma ferramenta junta-se a ela em vez de se perder.
        var reply = _notice is not null && WorkbenchScreen.IsVisible ? "\n" + _notice : "";
        if (_interruptedScanId is not null && _current is not null && !DeviceIds.Same(_current.Id, _interruptedScanId))
            ClearScanRecovery();
        if (_current is { State: not "ready" } waiting)
        {
            Prioritize();
            var status = waiting.State == "unauthorized"
                ? L10n.T(waiting.Kind == DeviceKind.Ios ? "connection.trust" : "connection.unlock") : StatusFor(waiting);
            if (waiting.State == "unauthorized" && HomeScreen.IsVisible && _report is null && reply.Length == 0)
                SessionBar.Visibility = Visibility.Collapsed;
            else Show((_report is null ? "" : L10n.T("ux.saved") + ". ") + status + reply);
            return;
        }
        if ((_report is null || _current is null || MatchesReport) && TryShowScanRecovery(Show))
        {
            if (_sessionAction is null) Prioritize();
            else
            {
                SessionCommand.Tag = "ativo";
                StateScreen.SetSessionPriority(true);
                HomeScreen.SetRecoveryAction(true);
            }
            return;
        }
        if (_current is not null && _report is not null && !MatchesReport)
        {
            var active = DeviceCaption.Label(_current.Label, _current.Id);
            var previous = DeviceCaption.Label(DeviceNames.Full(_report.Device), _reportDeviceId);
            var message = _reportDeviceId is not null ? L10n.F("connection.other", active, previous)
                : L10n.F("connection.linked", active);
            Prioritize(L10n.T(_reportDeviceId is null ? "connection.saved" : "connection.changed"));
            if (_reportDeviceId is not null && _current is { } plugged && CurrentReading(plugged.Id) is not null)
                Show(message + reply, L10n.T("ux.reading.open"),
                    () => { if (LeaveInspection() && _current == plugged) SwitchToDevice(plugged); });
            else
                Show(message + reply, L10n.T("connection.scan"), StartReading);
            return;
        }
        // Uma novidade vê-se primeiro; fechada, volta a espera pelos testes.
        if (_notice is not null)
        {
            Show(_notice, L10n.T("btn.close"), () => { _notice = null; UpdateSessionBar(); });
            return;
        }
        if (_testServer is not null)
        {
            Show(L10n.T("ux.phone.continue"), L10n.T("busy.cancel"), StopPhoneTest);
            return;
        }
        if (_verifyReport is not null && ReferenceEquals(_verifyReport, _report) && CanUseDevice)
        {
            Show(L10n.T("ux.afterwork"), L10n.T("ux.rescan"), StartReading);
            return;
        }
        if (_current is not null && _report is null && HomeScreen.Visibility != Visibility.Visible)
        {
            Show(StatusFor(_current), L10n.T("btn.scan"), StartReading);
            return;
        }
        if (_devices.Count > 1)
        {
            Show(L10n.F("ux.devices", _devices.Count, _current is null ? "" : DeviceCaption.Label(_current.Label, _current.Id)), L10n.T("ux.switch"),
                () => OpenDeviceMenu(SessionCommand));
            return;
        }
        SessionBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>Leituras dos aparelhos ligados, para ir e voltar sem ler tudo outra vez.</summary>
    private readonly Dictionary<string, DeviceReport> _readings = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _outdatedReadings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A pessoa escolheu outro aparelho: o ecrã passa a ser o dele, com a leitura que já tiver.</summary>
    private void SwitchToDevice(DetectedDevice device)
    {
        if (_busy || _sendBusy || _aiBusy) { SyncSelector(); return; }
        // O que foi escrito sem aparelho ligado não tem dono: fica aberto, e a
        // leitura seguinte pergunta de quem é.
        var loose = _reportDeviceId is null && _report?.HasManualData() == true;
        if (!loose && !DeviceIds.Same(_reportDeviceId, device.Id))
        {
            KeepReading();
            _report = CurrentReading(device.Id);
            _reportDeviceId = _report is null ? null : device.Id;
            _verifyReport = null;
            _reference = null;
            _lastAiReport = null;
            _notice = null;
            CompareHost.Content = null;
            ResultsList.ItemsSource = null;
            CloseTalk();
            if (_report is null)
            {
                VerificarStatus.Text = "";
                HealthText.Text = "";
                HealthText.Visibility = Visibility.Collapsed;
                RedesignNav.DeviceName = "";
            }
        }
        // Sem leitura dele, escolher o aparelho é pedir que se leia.
        if (!DeviceIds.Same(_reportDeviceId, device.Id))
            _autoScanAttempted.RemoveWhere(id => DeviceIds.Same(id, device.Id));
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        SelectDevice(device, announce: true);
        SyncSelector();
        ShowRedesign();
        RefreshResults();
        SyncReportButtons();
    }

    private DeviceReport? SavedReading(string id) => _readings.GetValueOrDefault(DeviceIds.Canonical(id) ?? id);

    /// <summary>Só a que ainda vale: quem saiu do cabo e voltou lê-se de novo, e guarda-se o que foi escrito à mão.</summary>
    private DeviceReport? CurrentReading(string id) =>
        _outdatedReadings.Contains(DeviceIds.Canonical(id) ?? id) ? null : SavedReading(id);

    private void KeepReading()
    {
        if (_report is null || _reportDeviceId is not { } id) return;
        var key = DeviceIds.Canonical(id) ?? id;
        _readings[key] = _report;
        _outdatedReadings.Remove(key);
    }

    private void StartReading()
    {
        if (_current?.State == "ready" && !_busy && ScanButton.IsEnabled)
            Scan_Click(ScanButton, new RoutedEventArgs());
    }

    private void SessionCommand_Click(object sender, RoutedEventArgs e) => _sessionAction?.Invoke();

    private bool LeaveInspection()
    {
        if (!_zoneChecklistOpen || !ChecklistScreen.IsDirty) return true;
        var answer = AppConfirmDialog.YesNoCancel(this, L10n.T("ux.draft"), L10n.T("chk.title"));
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) ChecklistScreen.SaveDraft();
        else ChecklistScreen.DiscardDraft();
        return true;
    }

    private void RestoreTab(string tab)
    {
        if (_zoneChecklistOpen || _scanReadingActive) return;
        if (tab == "instalar") ShowInstall();
        else if (tab == "bancada" && _profile == UserProfile.Tecnico)
        {
            // Guardar as Definições fecha a Bancada por um instante. Reabri-la
            // não é entrar de novo: o Voltar continua a levar à origem.
            var (returnTab, returnReport) = (_workbenchReturnTab, _workbenchReturnReport);
            ShowWorkbench();
            (_workbenchReturnTab, _workbenchReturnReport) = (returnTab, returnReport);
        }
        else if (_report is not null && tab == "resolver") ShowResolver();
        else if (_report is not null && tab == "entregar") ShowDelivery();
        else if (tab == "bancada") ShowRedesign();
    }

    private void CloseCustomerView()
    {
        _customerView?.Close();
        _customerView = null;
        CloseReportShare();
    }

    private void StopPhoneTest()
    {
        if (_testServer is null) return;
        _testServer.Dispose();
        _testServer = null;
        _phoneQr?.Close();
        _phoneQr = null;
        _ = _tunnel.ClearAsync();
        UpdateSessionBar();
    }

    private void EndSession()
    {
        if (_busy || _sendBusy || _aiBusy || !LeaveInspection()) return;
        _questionSessionGeneration++;
        _questionDrafts.Clear();
        ReplaceQuestion("");
        CloseTalk();
        CloseCustomerView();
        StopPhoneTest();
        InstallScreen.ClearSession();
        VerificarStatus.Text = "";
        HealthText.Text = "";
        HealthText.Visibility = Visibility.Collapsed;
        RedesignNav.DeviceName = "";
        _verifyReport = null;
        _reference = null;
        _sessionAction = null;
        _report = null;
        if (_reportDeviceId is { } ended)
        {
            _readings.Remove(DeviceIds.Canonical(ended) ?? ended);
            ForgetCoruja(ended);
        }
        _reportDeviceId = null;
        _lastAiReport = null;
        _notice = null;
        CompareHost.Content = null;
        ResultsList.ItemsSource = null;
        ClearScanRecovery();
        Console.Clear();
        ShowRedesign();
        SyncReportButtons();
    }

    private ContextMenu CreateSessionMenu(UIElement owner) => new()
    {
        PlacementTarget = owner, Placement = PlacementMode.Bottom,
        MaxHeight = Math.Max(240, ActualHeight - 80), FontSize = 14
    };

    private void AddDeviceItems(ItemCollection items)
    {
        var currentId = _current?.Id;
        var report = _report;
        bool CanSwitch(DetectedDevice device) => !_busy && !_sendBusy && !_aiBusy
            && currentId == _current?.Id && ReferenceEquals(report, _report) && _devices.Contains(device);
        foreach (var device in _devices)
        {
            var selected = DeviceIds.Same(_current?.Id, device.Id);
            var item = new MenuItem
            {
                Header = DeviceCaption.Label(device.Label, device.Id), Padding = new Thickness(12, 8, 18, 8),
                IsCheckable = true, IsChecked = selected,
                IsEnabled = !_busy && !_sendBusy && !_aiBusy
                    && (!selected || (!MatchesReport && (_report is not null || CurrentReading(device.Id) is not null)))
            };
            item.Click += (_, _) =>
            {
                if (CanSwitch(device) && LeaveInspection() && CanSwitch(device))
                    SwitchToDevice(device);
            };
            items.Add(item);
        }
    }

    private void OpenDeviceMenu(UIElement owner)
    {
        var menu = CreateSessionMenu(owner);
        AddDeviceItems(menu.Items);
        menu.IsOpen = true;
    }

    private ContextMenu BuildSessionMenu(UIElement owner)
    {
        var menu = CreateSessionMenu(owner);
        ItemCollection items = menu.Items;
        var report = _report;
        var deviceId = _current?.Id;
        var profile = _profile;
        bool SameContext() => ReferenceEquals(report, _report) && deviceId == _current?.Id && profile == _profile;
        bool LeaveInContext() => SameContext() && LeaveInspection() && SameContext() && !_busy;
        void Add(string label, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled, Padding = new Thickness(12, 8, 18, 8) };
            item.Click += (_, _) => { if (!_busy && SameContext()) run(); };
            items.Add(item);
        }
        void Group(string key, Action populate)
        {
            var group = new MenuItem { Header = L10n.T(key), Padding = new Thickness(12, 8, 18, 8) };
            items.Add(group);
            var parent = items;
            items = group.Items;
            populate();
            items = parent;
        }
        void Tool(Button button, bool allowed)
        {
            var label = (button.Parent is ToolRow row ? row.Header : button.Content)?.ToString() ?? "";
            Add(label, () =>
            {
                if (!button.IsEnabled || !LeaveInContext() || !button.IsEnabled) return;
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }, allowed && button.IsEnabled);
        }

        if (_devices.Count > 1 || (_devices.Count == 1 && (!DeviceIds.Same(_current?.Id, _devices[0].Id)
            || (!MatchesReport && (_report is not null || CurrentReading(_devices[0].Id) is not null)))))
        {
            Group("nav.devices", () => AddDeviceItems(items));
            items.Add(new Separator());
        }
        Add(L10n.T(_report is null || !MatchesReport ? "btn.scan" : "ux.rescan"),
            _report is null || !MatchesReport ? StartReading : RescanFromState, _current?.State == "ready");
        Add(L10n.T("ux.prepare"), () =>
        {
            if (InstallScreen.Visibility != Visibility.Visible && LeaveInContext()) ShowInstall();
        });
        Add(L10n.T("ux.history"), () => ShowHistory(false));
        if (_profile == UserProfile.Tecnico)
            Add(L10n.T("ux.workbench"), () =>
            {
                if (WorkbenchScreen.Visibility != Visibility.Visible && LeaveInContext()) ShowWorkbench();
            }, (_report is null || CanUseDevice) && !AssistantScreen.AgentActive && !_scanReadingActive);
        if (_report is not null)
        {
            items.Add(new Separator());
            Group("nav.reportActions", () =>
            {
                Add(L10n.T("ux.tests"), () =>
                {
                    if (LeaveInContext() && CanUseDevice) Test_Click(TestButton, new RoutedEventArgs());
                }, CanUseDevice);
                Add(L10n.T("chk.title"), () => { if (!_zoneChecklistOpen) ShowZoneChecklist(); }, MatchesReport || _current is null);
                Add(L10n.T("ux.compare"), () =>
                {
                    if (!LeaveInContext() || _report is null || !MatchesReport) return;
                    var initial = new DeviceReport { CollectedAt = _report.CollectedAt,
                        Platform = _report.Platform, Device = new DeviceIdentity { Serial = _report.Device.Serial } };
                    foreach (var (key, result) in _report.SnapshotResults())
                        initial.Set(key, result.Status, result.Value, result.Detail);
                    _reference = initial;
                    NotifyUser(L10n.T("ux.reference"));
                }, MatchesReport && _report.Device.Serial is { Length: > 0 });
                Add(L10n.T("ux.export"), () => Export_Click(this, new RoutedEventArgs()));
                if (_customerView is not null) Add(L10n.T("ux.customer.close"), CloseCustomerView);
            });
        }
        if (_profile != UserProfile.Particular)
        {
            if (_report is null) items.Add(new Separator());
            Group("nav.shopActions", () =>
            {
                Tool(ServiceButton, _report is null || MatchesReport || _current is null);
                Tool(ChecklistButton, _report is null || MatchesReport || _current is null);
            });
        }
        if (_profile == UserProfile.Tecnico)
        {
            Group("nav.tools", () =>
            {
                var target = _report is null || CanUseDevice;
                Tool(BenchButton, target);
                Tool(PerfButton, target);
                Tool(DeepButton, target);
                Tool(MirrorButton, target);
                Tool(AppsButton, target);
                Tool(MaintenanceButton, target);
                items.Add(new Separator());
                Tool(CompareButton, _report is not null);
                Tool(AiButton, _report is not null);
                Tool(MaintenanceAiButton, _report is not null);
                Tool(LogButton, true);
            });
        }
        if (UpdateButton.Visibility == Visibility.Visible) Tool(UpdateButton, true);
        items.Add(new Separator());
        Add(L10n.T("feedback.title"), OpenFeedback);
        if (_report is not null)
        {
            items.Add(new Separator());
            Add(L10n.T("ux.end"), EndSession, !_sendBusy && !_aiBusy);
        }
        return menu;
    }

    private void SessionMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = BuildSessionMenu((UIElement)sender);
        menu.IsOpen = true;
    }

    // Os resultados históricos são consultados em separado. Nunca substituem o alvo USB.
    private void ShowHistory(bool todayOnly)
    {
        var reports = _history.All().Where(r => !todayOnly || r.CollectedAt.LocalDateTime.Date == DateTime.Today)
            .OrderByDescending(r => r.CollectedAt).ToArray();
        var dialog = new Window
        {
            Title = L10n.T(todayOnly ? "home.today.title" : "ux.history"), Owner = this,
            Width = Math.Min(700, ActualWidth), Height = Math.Min(570, ActualHeight),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.SetResourceReference(BackgroundProperty, "BgBrush");
        dialog.SetResourceReference(ForegroundProperty, "FgBrush");
        var root = new DockPanel { Margin = new Thickness(20) };
        var search = new TextBox { Padding = new Thickness(9), Margin = new Thickness(0,0,0,12) };
        AutomationProperties.SetName(search, L10n.T("ux.search"));
        var title = new TextBlock { Text = L10n.T("ux.search"), Margin = new Thickness(0,0,0,6) };
        var list = new ListBox { MaxHeight = 155, Margin = new Thickness(0,0,0,12) };
        var details = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14 };
        foreach (Control control in new Control[] { list, search, details })
        {
            control.SetResourceReference(BackgroundProperty, "PanelBrush");
            control.SetResourceReference(ForegroundProperty, "FgBrush");
            control.SetResourceReference(BorderBrushProperty, "LineBrush");
        }
        foreach (var item in new FrameworkElement[] { title, search, list })
        {
            DockPanel.SetDock(item, Dock.Top);
            root.Children.Add(item);
        }
        root.Children.Add(details);
        dialog.Content = root;
        string Label(DeviceReport r) => $"{r.CollectedAt.LocalDateTime:dd-MM-yyyy HH:mm}    {DeviceNames.Full(r.Device)}    {r.Device.Serial}";
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: DeviceReport report }) return;
            var state = DeviceStatePresenter.Build(report);
            details.Text = string.Join(Environment.NewLine, new[] { state.Headline, state.Subtitle, "" }
                .Concat(state.Items.Select(i => $"{ResultStatusLabel(i.Status)}, {i.Title}, {i.Summary}")));
        };
        void Filter()
        {
            list.Items.Clear();
            foreach (var r in reports.Where(r => Label(r).Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)))
                list.Items.Add(new ListBoxItem { Content = Label(r), Tag = r, Padding = new Thickness(6) });
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            else details.Text = L10n.T("ux.empty");
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        dialog.ShowDialog();
    }
}
