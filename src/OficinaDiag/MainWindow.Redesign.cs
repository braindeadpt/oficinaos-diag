using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Install;
using OficinaDiag.Profiles;
using OficinaDiag.Views;

namespace OficinaDiag;

/// <summary>
/// Integração do shell DG-UX2 com o pipeline legado. O shell novo fica por
/// cima; os painéis antigos continuam a existir para as fases ainda não
/// redesenhadas e para as ações técnicas já provadas.
/// </summary>
public partial class MainWindow : Window
{
    private UserProfile _profile = UserProfile.Balcao;
    private DeviceStatePresentation? _statePresentation;
    private bool _zoneChecklistOpen;
    private DateTimeOffset? _deviceConnectedSince;
    private readonly HashSet<string> _autoScanAttempted = new(StringComparer.OrdinalIgnoreCase);
    // Costura do harness: ligar aparelhos sintéticos não pode abrir o prompt
    // de consentimento do scan. Em produção fica sempre true.
    private static bool _autoScanAoLigar = true;

    private void InitializeRedesign()
    {
        var storedProfile = ProfileStore.Load(_config);
        _profile = storedProfile ?? UserProfile.Balcao;
        RedesignHeader.CurrentProfile = _profile;
        RedesignHeader.ShowProfileSwitch = _profile != UserProfile.Particular;
        RedesignHeader.SettingsRequested += (_, _) =>
        {
            if (_busy) return;
            var tab = RedesignNav.CurrentTab;
            Config_Click(ConfigButton, new RoutedEventArgs());
            UpdateHomeFooter();
            // O perfil também se muda nas Definições — entra pelo mesmo
            // portão do consentimento que o toggle do cabeçalho.
            var chosen = ProfileStore.Load(_config);
            if (chosen is not null && chosen != _profile) ApplyProfile(chosen.Value);
            RestoreTab(tab);
        };
        RedesignHeader.ProfileRequested += (_, profile) => ApplyProfile(profile);
        RedesignHeader.ShowClientRequested += (_, _) => ShowCustomerMode();
        RedesignNav.TabRequested += (_, tab) =>
        {
            if (_busy || !LeaveInspection()) return;
            if (tab == "estado") { ShowRedesign(); return; }
            if (tab == "resolver") { ShowResolver(); return; }
            if (tab == "instalar") { ShowInstall(); return; }
            else if (tab == "entregar") ShowDelivery();
        };
        HomeScreen.TodayRequested += (_, _) => ShowTodayDialog();
        HomeScreen.CancelOperationRequested += (_, _) => _opCts?.Cancel();
        StateScreen.NextRequested += (_, next) =>
        {
            if (_busy) return;
            if (next == "tests")
            {
                if (CanUseDevice) Test_Click(TestButton, new RoutedEventArgs());
                else NotifyUser(L10n.T("log.test.mismatch"));
            }
            else if (next == "resolver") ShowResolver();
            else if (next == "inspect") ShowZoneChecklist();
            else if (next == "rescan") StartReading();
            else if (next == "client") ShowCustomerMode();
            else Client_Click(ClientButton, new RoutedEventArgs());
        };
        StateScreen.RepairRequested += (_, _) => Send_Click(SendButton, new RoutedEventArgs());
        StateScreen.SaveRequested += (_, _) => Export_Click(ExportButton, new RoutedEventArgs());
        StateScreen.AiRequested += (_, _) => Ai_Click(AiButton, new RoutedEventArgs());
        StateScreen.ChecklistRequested += (_, _) => ShowZoneChecklist();
        ChecklistScreen.Saved += (_, _) =>
        {
            ApplyGrade();
            SyncReportButtons();
            Log(L10n.T("log.checklist.saved"));
            HideZoneChecklist();
        };
        ResolverScreen.ApplyRequested += (_, actions) =>
        {
            if (OpenMaintenance(ResolutionPlanner.RecipeInputs(actions)))
            {
                _verifyReport = _report;
                ShowResolver();
                UpdateSessionBar();
            }
        };
        ResolverScreen.BudgetRequested += (_, key) => AddHardwareToQuote(key);
        ResolverScreen.HistoryRequested += (_, _) => OpenRecipeAuditFolder();
        // «O que é o modo técnico?» abre o diálogo de consentimento: explica
        // o que muda e, se a pessoa assumir a responsabilidade, já entra.
        ResolverScreen.TechnicianInfoRequested += (_, _) =>
        {
            if (ShowTechnicianConsent()) ApplyProfile(UserProfile.Tecnico, consentGiven: true);
        };
        DeliveryScreen.NextDeviceRequested += (_, _) => EndSession();
        DeliveryScreen.DeliverRequested += (_, _) => MarkDelivered();
        DeliveryScreen.QrRequested += (_, _) => ShowReportQr();
        DeliveryScreen.ExportRequested += (_, _) => Client_Click(ClientButton, new RoutedEventArgs());
        DeliveryScreen.LabelRequested += (_, _) => Label_Click(LabelButton, new RoutedEventArgs());
        DeliveryScreen.InsuranceRequested += (_, _) => Insurance_Click(InsuranceButton, new RoutedEventArgs());
        StateScreen.LogRefreshRequested += (_, _) => StateScreen.SetLogText(Console.Text);
        StateScreen.TestRequested += (_, item) =>
        {
            if (item.Key?.StartsWith("checklist.", StringComparison.Ordinal) == true)
                ShowZoneChecklist();
            else
                Test_Click(TestButton, new RoutedEventArgs());
        };
        InstallScreen.ShopRequested += (_, _) =>
        {
            Config_Click(ConfigButton, new RoutedEventArgs());
            var profile = ProfileStore.Load(_config);
            if (profile is not null && profile != _profile) ApplyProfile(profile.Value);
            ShowInstall();
        };
        InstallScreen.InstallRequested += async (_, voucher) => await OpenCorujaInstallAsync(voucher);
        FirstRunScreen.Completed += (_, profile) => CompleteFirstRun(profile);
        UpdateHomeFooter();
        _ = VerifyToolsForHomeAsync();
        ShowRedesign();
        if (storedProfile is null) ShowFirstRun();
        else if (_profile == UserProfile.Tecnico && !TechnicianConsent.IsAccepted(_config))
        {
            // Versão do texto subiu (ou nunca foi aceite neste PC): volta a
            // perguntar uma vez, já com a janela montada. Recusar cai no simples.
            Dispatcher.InvokeAsync(() =>
            {
                if (!ShowTechnicianConsent()) ApplyProfile(UserProfile.Balcao);
            }, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Portão único do perfil: entrar em técnico — pelo cabeçalho, pela
    /// primeira utilização ou pelas Definições — passa pelo consentimento
    /// enquanto a versão do texto não estiver aceite. Sair é um toque.
    /// </summary>
    private void ApplyProfile(UserProfile profile, bool consentGiven = false)
    {
        if (profile == UserProfile.Tecnico && !consentGiven
            && !TechnicianConsent.IsAccepted(_config))
        {
            // Ficou no modo simples. As Definições gravam o perfil antes deste
            // portão correr — a recusa repõe o que estava, senão o próximo
            // arranque entrava em técnico sem consentimento.
            if (!ShowTechnicianConsent())
            {
                ProfileStore.Save(_config, _profile);
                return;
            }
        }
        var tab = RedesignNav.CurrentTab;
        _profile = profile;
        RedesignHeader.CurrentProfile = profile;
        RedesignHeader.ShowProfileSwitch = profile != UserProfile.Particular;
        ProfileStore.Save(_config, profile);
        RefreshResults();
        RestoreTab(tab);
    }

    /// <summary>Diálogo modal próprio do modo técnico — nunca MessageBox.</summary>
    private bool ShowTechnicianConsent()
    {
        var dialog = new TechnicianConsentDialog { Owner = this };
        if (dialog.ShowDialog() != true) return false;
        TechnicianConsent.Accept(_config);
        return true;
    }

    /// <summary>Primeira utilização: cobre tudo até haver perfil escolhido.</summary>
    private void ShowFirstRun()
    {
        RedesignShell.IsEnabled = false;
        FirstRunScreen.Visibility = Visibility.Visible;
    }

    private void CompleteFirstRun(UserProfile profile)
    {
        // A língua escolhida no ecrã já está viva na UI; fica gravada agora.
        _config.Language = L10n.Current;
        if (profile == UserProfile.Tecnico && !TechnicianConsent.IsAccepted(_config))
        {
            // Sem consentimento não há modo técnico — cai no simples de loja.
            if (!ShowTechnicianConsent()) profile = UserProfile.Balcao;
        }
        ProfileStore.Save(_config, profile);
        _profile = profile;
        RedesignHeader.CurrentProfile = profile;
        RedesignHeader.ShowProfileSwitch = profile != UserProfile.Particular;
        RedesignShell.IsEnabled = true;
        FirstRunScreen.Visibility = Visibility.Collapsed;
        RefreshResults();
        if (_current is not null) MaybeQueueAutoScan(_current);
    }

    /// <summary>Separador Instalar (ecrã 4) — Coruja e TV Bela.</summary>
    private void ShowInstall()
    {
        _zoneChecklistOpen = false;
        RedesignShell.Visibility = Visibility.Visible;
        LegacyShell.Visibility = Visibility.Collapsed;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Visible;
        var installPlan = InstallPlanner.Build(_report);
        InstallScreen.SetPlan(installPlan);
        InstallScreen.SetAccess(_config.GetShopToken() is not null);
        _ = UpdateCorujaCompatAsync(installPlan);
        RedesignNav.DeviceName = _report is not null ? DeviceStatePresenter.Build(_report).DeviceName : "";
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "instalar";
        RedesignNav.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Verificação real das ferramentas empacotadas. Não finge um download:
    /// cada passo da barra é uma verificação concreta e o resultado final é
    /// «prontas» ou a lista do que falta.
    /// </summary>
    private async Task VerifyToolsForHomeAsync()
    {
        var missing = new List<string>();
        HomeScreen.SetToolProgress(15, L10n.T("home.tools.preparing"));
        await Task.Yield();
        if (!File.Exists(_adbPath)) missing.Add("adb");
        HomeScreen.SetToolProgress(55, L10n.T("home.tools.preparing"));
        await Task.Yield();
        if (IosToolPath("idevicediagnostics.exe") is null || IosToolPath("ideviceinstaller.exe") is null)
            missing.Add("libimobiledevice");
        HomeScreen.SetToolProgress(100, L10n.T("home.tools.preparing"));
        await Task.Yield();
        if (missing.Count == 0) HomeScreen.SetToolReady();
        else HomeScreen.SetToolMissing(string.Join(", ", missing));
    }

    private static string? IosToolPath(string name)
    {
        var baseDir = AppContext.BaseDirectory;
        var exe = Path.Combine(baseDir, name);
        if (File.Exists(exe)) return exe;
        exe = Path.Combine(baseDir, "runtimes", "win-x64", "native", name);
        return File.Exists(exe) ? exe : null;
    }

    private void UpdateHomeFooter()
    {
        var paired = _config.GetShopToken() is not null;
        var today = _history.All().Where(r => r.CollectedAt.LocalDateTime.Date == DateTime.Today)
            .Select(r => r.Device.Serial ?? r.CollectedAt.UtcTicks.ToString(CultureInfo.InvariantCulture))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var shop = _config.PairedShopName ?? _config.ShopName;
        HomeScreen.SetShop(paired, shop, today);
    }

    private void ShowRedesign()
    {
        _zoneChecklistOpen = false;
        RedesignShell.Visibility = Visibility.Visible;
        LegacyShell.Visibility = Visibility.Collapsed;
        UpdateRedesignReport();
    }

    /// <summary>Checklist físico dentro do separador Estado — não é um separador novo.</summary>
    private void ShowZoneChecklist()
    {
        if (_busy) return;
        if (_current is not null && _report is not null && !MatchesReport)
        {
            UpdateSessionBar();
            return;
        }
        if (!EnsureChecklistReport() || _report is null) return;
        _zoneChecklistOpen = true;
        RedesignShell.Visibility = Visibility.Visible;
        LegacyShell.Visibility = Visibility.Collapsed;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Visible;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        var family = _report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : "holepunch";
        ChecklistScreen.SetReport(_report, family);
        RedesignNav.DeviceName = DeviceStatePresenter.Build(_report).DeviceName;
        RedesignNav.DeviceStatus = L10n.T("chk.title");
        RedesignNav.CurrentTab = "estado";
        RedesignNav.Visibility = Visibility.Visible;
        ChecklistScreen.Focus();
    }

    private void HideZoneChecklist()
    {
        _zoneChecklistOpen = false;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        UpdateRedesignReport();
    }

    /// <summary>Resolver redesenhado; a execução continua na receita auditada já existente.</summary>
    private void ShowResolver()
    {
        _zoneChecklistOpen = false;
        RedesignShell.Visibility = Visibility.Visible;
        LegacyShell.Visibility = Visibility.Collapsed;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Visible;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        var canApply = CanUseDevice && _current?.Kind == DeviceKind.Android;
        ResolverScreen.SetContext(_statePresentation, _report);
        ResolverScreen.SetPlan(ResolutionPlanner.Build(_report),
            _profile == UserProfile.Tecnico, canApply, _report is not null);
        if (_report is not null)
            RedesignNav.DeviceName = DeviceStatePresenter.Build(_report).DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "resolver";
        RedesignNav.Visibility = Visibility.Visible;
    }

    /// <summary>Entregar redesenhado: usa o scan anterior do mesmo serial quando existe.</summary>
    private void ShowDelivery()
    {
        _zoneChecklistOpen = false;
        RedesignShell.Visibility = Visibility.Visible;
        LegacyShell.Visibility = Visibility.Collapsed;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Visible;
        InstallScreen.Visibility = Visibility.Collapsed;

        DeviceReport? previous = null;
        if (_report?.Device.Serial is { Length: > 0 } serial)
        {
            previous = _reference is not null && _reference.Device.Serial == serial &&
                _reference.CollectedAt < _report.CollectedAt ? _reference : _history.ForSerial(serial)
                .Where(p => p.CollectedAt < _report.CollectedAt)
                .LastOrDefault();
        }
        DeliveryScreen.SetPlan(_report is null
            ? new DeliveryPlan(false, null, DateTimeOffset.Now, [])
            : DeliveryPlanner.Build(_report, previous), _report is not null, _profile == UserProfile.Particular);
        if (_report is not null)
            RedesignNav.DeviceName = DeviceStatePresenter.Build(_report).DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "entregar";
        RedesignNav.Visibility = Visibility.Visible;
    }

    /// <summary>Registo local e auditável da entrega — não finge fechar a ficha da loja.</summary>
    private void MarkDelivered()
    {
        if (_report is null) return;
        var now = DateTimeOffset.Now.LocalDateTime.ToString("dd-MM-yyyy HH:mm",
            CultureInfo.InvariantCulture);
        if (_report.Results.TryGetValue("service.delivery", out var existing))
        {
            Log(L10n.F("delivery.already", existing.Value ?? now));
            return;
        }
        _report.Set("service.delivery", "info", now, "Aparelho entregue ao cliente");
        _history.Update(_report);
        SyncReportButtons();
        Log(L10n.F("delivery.marked", now));
        ShowDelivery();
    }

    /// <summary>
    /// «Juntar ao orçamento» não inventa uma integração que a app da loja ainda
    /// não tem: grava o item físico em service.quote.*, que é manual, fica no
    /// relatório/JSON exportado e sobrevive a rescans.
    /// </summary>
    private void AddHardwareToQuote(string hardwareKey)
    {
        if (_report is null) return;
        var titleKey = $"resolver.hardware.{hardwareKey}.title";
        // A nota fica apenas neste diagnóstico.
        var removed = _report.Results.Remove(ResolutionPlanner.QuoteKey(hardwareKey));
        if (!removed) _report.Set(ResolutionPlanner.QuoteKey(hardwareKey), "info",
            L10n.T(titleKey), L10n.T($"resolver.evidence.{hardwareKey}"));
        _history.Update(_report);
        SyncReportButtons();
        NotifyUser(L10n.F(removed ? "ux.removed" : "resolver.hardware.added", L10n.T(titleKey)));
        ShowResolver();
    }

    private static void OpenRecipeAuditFolder()
    {
        var journal = new Recipes.RecipeRunJournal();
        var dir = Path.GetDirectoryName(journal.FilePath);
        if (dir is null) return;
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir)
        {
            UseShellExecute = true,
        });
    }

    private void ShowLegacyStage(PipelineStage stage, string? redesignTab = null)
    {
        if (redesignTab is not null) RedesignNav.CurrentTab = redesignTab;
        SelectStage(stage);
        RedesignShell.Visibility = Visibility.Collapsed;
        LegacyShell.Visibility = Visibility.Visible;
    }

    /// <summary>Mostra Início até haver relatório; depois mostra o Estado do relatório atual.</summary>
    private void UpdateRedesignReport()
    {
        UpdateSessionBar();
        RedesignNav.SetPersonal(_profile == UserProfile.Particular);
        RedesignHeader.ShowClientAvailable = _report is not null && _profile != UserProfile.Particular;
        if (_report is null)
        {
            _statePresentation = null;
            HomeScreen.Visibility = Visibility.Visible;
            StateScreen.Visibility = Visibility.Collapsed;
            ChecklistScreen.Visibility = Visibility.Collapsed;
            ResolverScreen.Visibility = Visibility.Collapsed;
            DeliveryScreen.Visibility = Visibility.Collapsed;
            InstallScreen.Visibility = Visibility.Collapsed;
            RedesignNav.Visibility = Visibility.Collapsed;
            return;
        }

        if (_zoneChecklistOpen)
        {
            HomeScreen.Visibility = Visibility.Collapsed;
            StateScreen.Visibility = Visibility.Collapsed;
            ChecklistScreen.Visibility = Visibility.Visible;
            RedesignNav.DeviceStatus = L10n.T("chk.title");
            RedesignNav.CurrentTab = "estado";
            RedesignNav.Visibility = Visibility.Visible;
            return;
        }

        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        _statePresentation = DeviceStatePresenter.Build(_report);
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        var family = _report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : "holepunch";
        StateScreen.SetState(_statePresentation, Console.Text, _config.AttendantName, version,
            family, _profile == UserProfile.Tecnico);
        StateScreen.ConfigureNext(_statePresentation, CanUseDevice, MatchesReport || _current is null, _profile);
        RedesignNav.DeviceName = _statePresentation.DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "estado";
        RedesignNav.Visibility = Visibility.Visible;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Visible;
    }

    private string ConnectedText()
    {
        if (_report is not null && !MatchesReport) return L10n.T("ux.saved");
        if (_current is null || _deviceConnectedSince is not { } since) return "";
        var minutes = Math.Max(0, (int)(DateTimeOffset.Now - since).TotalMinutes);
        return minutes == 0 ? L10n.T("state.connected.now") : L10n.F("state.connected.min", minutes);
    }

    private void MaybeQueueAutoScan(DetectedDevice device)
    {
        // O Início promete — e a maqueta depende — que ligar o cabo chega.
        // Uma tentativa por aparelho/sessão evita ciclar scans se o técnico
        // recusar o consentimento do bugreport ou se a recolha falhar.
        if (!_autoScanAoLigar || RedesignShell.Visibility != Visibility.Visible) return;
        if (device.State != "ready" || _busy || _zoneChecklistOpen || FirstRunScreen.Visibility == Visibility.Visible) return;
        if (_report is not null && _reportDeviceId is not null) return;
        if (DeviceIds.Same(_reportDeviceId, device.Id)) return;
        if (!_autoScanAttempted.Add(device.Id)) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_current?.Id == device.Id && !_busy && !_zoneChecklistOpen && _reportDeviceId is null && RedesignShell.Visibility == Visibility.Visible)
                Scan_Click(ScanButton, new RoutedEventArgs());
        }, DispatcherPriority.Background);
    }

    private void ShowCustomerMode()
    {
        if (_statePresentation is null)
        {
            Log(L10n.T("log.noreport"));
            return;
        }
        var shop = _config.PairedShopName ?? _config.ShopName ?? "";
        var customer = DeviceStatePresenter.BuildCustomer(_statePresentation, shop);
        var family = _report?.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) == true
            ? "iphone" : "holepunch";
        CloseCustomerView();
        var window = _customerView = new CustomerWindow { Owner = this };
        window.Closed += (_, _) => { if (_customerView == window) _customerView = null; };
        window.SetPresentation(customer, family);
        PositionOnSecondMonitorIfPresent(window);
        window.Show();
        window.Focus();
    }

    /// <summary>
    /// Posiciona a janela no primeiro monitor que não é o do técnico. Se só
    /// houver um monitor, não toca em nada e ela abre maximizada aí mesmo.
    /// A posição é feita antes do maximize; em multi-DPI usa a escala da
    /// janela principal, que é a única conversão disponível antes do handle.
    /// </summary>
    private void PositionOnSecondMonitorIfPresent(Window window)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            var monitors = MonitorRects();
            if (monitors.Count < 2) return;
            var source = PresentationSource.FromVisual(this);
            var toDevice = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var fromDevice = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            var centerX = (int)((Left + Width / 2) * toDevice);
            var centerY = (int)((Top + Height / 2) * toDevice);
            NativeRect? found = null;
            foreach (var monitor in monitors)
            {
                if (centerX >= monitor.Left && centerX < monitor.Right
                    && centerY >= monitor.Top && centerY < monitor.Bottom)
                    continue;
                found = monitor;
                break;
            }
            if (found is not { } other || other.Right <= other.Left) return;
            window.WindowState = WindowState.Normal;
            window.Left = other.Left * fromDevice + 10;
            window.Top = other.Top * fromDevice + 10;
            window.Width = Math.Min(1000, (other.Right - other.Left) * fromDevice - 20);
            window.Height = Math.Min(700, (other.Bottom - other.Top) * fromDevice - 20);
            window.Loaded += (_, _) => window.WindowState = WindowState.Maximized;
        }
        catch { /* multi-monitor é best-effort; um monitor continua a funcionar */ }
    }

    private sealed record NativeRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNativoMonitor { public int Left, Top, Right, Bottom; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RectNativoMonitor rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    private static List<NativeRect> MonitorRects()
    {
        var rects = new List<NativeRect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _2, ref RectNativoMonitor rect, IntPtr _3) =>
        {
            rects.Add(new NativeRect(rect.Left, rect.Top, rect.Right, rect.Bottom));
            return true;
        }, IntPtr.Zero);
        return rects;
    }

    private void ShowTodayDialog() => ShowHistory(todayOnly: true);
}
