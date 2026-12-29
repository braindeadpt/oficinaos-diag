using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.History;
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
    private string? _workbenchReturnTab;
    private WeakReference<DeviceReport>? _workbenchReturnReport;
    // A entrada na app (primeira utilização ou consentimento do modo técnico)
    // é um momento modal: ligar o cabo aqui não pode abrir o prompt do
    // bugreport por baixo/à frente dela. O scan automático espera e arranca
    // quando a entrada fecha — o aparelho continua ligado, não se perde nada.
    private bool _firstRunOpen;
    private bool _technicianConsentOpen;
    private TechnicianConsentDialog? _technicianConsentDialog;
    private bool EntradaEmCurso => _firstRunOpen || _technicianConsentOpen || _reportsAskOpen;
    private DateTimeOffset? _deviceConnectedSince;
    private readonly HashSet<string> _autoScanAttempted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _autoScanDetachedUtc = new(StringComparer.OrdinalIgnoreCase);
    // Costura do harness: ligar aparelhos sintéticos não pode abrir o prompt
    // de consentimento do scan. Em produção fica sempre true.
    private static bool _autoScanAoLigar = true;

    private void InitializeRedesign()
    {
        var storedProfile = ProfileStore.Load(_config);
        _profile = storedProfile ?? UserProfile.Balcao;
        RedesignHeader.CurrentProfile = _profile;
        RedesignHeader.ShowProfileSwitch = true;
        RedesignHeader.SettingsRequested += (_, _) =>
        {
            if (_busy) return;
            var tab = RedesignNav.CurrentTab;
            var report = _report;
            var device = _current?.Id;
            // O perfil gravado nas Definições é aplicado no próprio
            // OpenSettings — vale para todos os caminhos que abrem o diálogo.
            OpenSettingsThen(() =>
            {
                UpdateHomeFooter();
                if (ReferenceEquals(report, _report) && DeviceIds.Same(device, _current?.Id))
                    RestoreTab(tab);
            });
        };
        RedesignHeader.ProfileRequested += (_, profile) => { if (!_busy && !_technicianConsentOpen) ApplyProfile(profile); };
        RedesignHeader.ShowClientRequested += (_, _) => ShowCustomerMode();
        RedesignNav.TabRequested += (_, tab) =>
        {
            if (_busy) return;
            if (tab == RedesignNav.CurrentTab && !(tab == "estado" && _zoneChecklistOpen))
            {
                if (tab == "estado") StateScreen.ShowArea(null);
                return;
            }
            if (!LeaveInspection()) return;
            if (tab == "estado") { ReturnToOverview(); return; }
            if (tab == "resolver") { ShowResolver(); return; }
            if (tab == "instalar") { ShowInstall(); return; }
            if (tab == "bancada") { _manualTools = false; ShowWorkbench(); return; }
            else if (tab == "entregar") ShowDelivery();
        };
        HomeScreen.TodayRequested += (_, _) => ShowTodayDialog();
        HomeScreen.CancelOperationRequested += (_, _) => RequestCancel();
        HomeScreen.ScanRequested += (_, _) => Scan_Click(ScanButton, new RoutedEventArgs());
        HomeScreen.ScanSkipRequested += (_, _) => _scanControl?.SkipCurrentStep();
        HomeScreen.ScanRetryRequested += (_, _) => ResolveScanFailure(AndroidScanFailureDecision.Retry);
        HomeScreen.ScanErrorSkipRequested += (_, _) =>
        {
            // Normalmente há uma decisão pendente no coletor. Se não houver,
            // o botão continua a fazer aquilo que promete: salta o passo atual
            // em vez de ser um clique morto.
            if (!ResolveScanFailure(AndroidScanFailureDecision.Skip))
                _scanControl?.SkipCurrentStep();
        };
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
            else if (next == "delivery") ShowDelivery();
            else Client_Click(this, new RoutedEventArgs());
        };
        StateScreen.RepairRequested += (_, _) => Send_Click(this, new RoutedEventArgs());
        StateScreen.SaveRequested += (_, _) => Export_Click(this, new RoutedEventArgs());
        StateScreen.RescanRequested += (_, _) => RescanFromState();
        StateScreen.WorkbenchRequested += (_, _) => { _manualTools = false; ShowWorkbench(); };
        StateScreen.ChecklistRequested += (_, _) => ShowZoneChecklist();
        ChecklistScreen.Saved += (_, _) =>
        {
            var saved = SaveManualResults();
            SyncReportButtons();
            if (saved) Log(L10n.T("log.checklist.saved"));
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
            if (_busy || _technicianConsentOpen) return;
            if (ShowTechnicianConsent()) ApplyProfile(UserProfile.Tecnico, consentGiven: true);
        };
        DeliveryScreen.NextDeviceRequested += (_, _) => EndSession();
        DeliveryScreen.DiagnosisRequested += (_, _) =>
        {
            if (!_busy && LeaveInspection()) ReturnToOverview();
        };
        DeliveryScreen.DeliverRequested += (_, _) => MarkDelivered();
        DeliveryScreen.QrRequested += (_, _) => ShowReportQr();
        DeliveryScreen.ExportRequested += (_, _) => Client_Click(this, new RoutedEventArgs());
        DeliveryScreen.LabelRequested += (_, _) => Label_Click(this, new RoutedEventArgs());
        DeliveryScreen.InsuranceRequested += (_, _) => Insurance_Click(this, new RoutedEventArgs());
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
            OpenSettingsThen(ShowInstall);
        };
        InitializeAssistant();
        InitializeAgent();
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
                if (!IsLoaded || _technicianConsentOpen
                    || _profile != UserProfile.Tecnico
                    || TechnicianConsent.IsAccepted(_config))
                    return;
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
        if (_technicianConsentOpen) return;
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
        RedesignHeader.ShowProfileSwitch = true;
        ProfileStore.Save(_config, profile);
        RefreshResults();
        RestoreTab(tab);
    }

    /// <summary>Diálogo modal próprio do modo técnico — nunca MessageBox.</summary>
    private bool ShowTechnicianConsent()
    {
        if (_technicianConsentOpen)
        {
            _technicianConsentDialog?.Activate();
            return false;
        }
        var dialog = new TechnicianConsentDialog { Owner = this };
        _technicianConsentOpen = true;
        _technicianConsentDialog = dialog;
        try
        {
            if (dialog.ShowDialog() != true) return false;
            TechnicianConsent.Accept(_config);
            return true;
        }
        finally
        {
            _technicianConsentDialog = null;
            _technicianConsentOpen = false;
            // Um aparelho ligado durante o consentimento foi adiado; com o
            // modal fechado, o scan automático volta a poder arrancar. Se a
            // primeira utilização ainda estiver por cima, o MaybeQueue sai
            // logo e quem retoma é o CompleteFirstRun.
            _ = AskAboutReportsAsync();
            if (_current is not null) MaybeQueueAutoScan(_current);
        }
    }

    /// <summary>Primeira utilização: cobre tudo até haver perfil escolhido.</summary>
    private void ShowFirstRun()
    {
        RedesignShell.IsEnabled = false;
        _firstRunOpen = true;
        FirstRunScreen.Visibility = Visibility.Visible;
    }

    private void CompleteFirstRun(UserProfile profile)
    {
        if (!_firstRunOpen || _technicianConsentOpen) return;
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
        RedesignHeader.ShowProfileSwitch = true;
        RedesignShell.IsEnabled = true;
        _firstRunOpen = false;
        CrescerDepoisDaPrimeiraUtilizacao();
        FirstRunScreen.Visibility = Visibility.Collapsed;
        RefreshResults();
        // O aparelho ligado enquanto a pessoa escolhia perfil/idioma não
        // correu scan nenhum — agora que a entrada fechou, cumpre-se a
        // promessa do Início («o diagnóstico começa sozinho»), já depois da
        // pergunta sobre os erros.
        _ = AskAboutReportsAsync();
        if (_current is not null) MaybeQueueAutoScan(_current);
    }

    private InstallPlan CurrentInstallPlan()
    {
        var plan = InstallPlanner.Build(_report);
        return _reportDeviceId is { } id && _corujaActiveOn.Contains(DeviceIds.Canonical(id) ?? id)
            ? plan with { Installed = true } : plan;
    }

    /// <summary>
    /// Se o passo da segurança foi saltado, pergunta-se agora ao telemóvel:
    /// sem isto, o ecrã pedia um código para uma Coruja que já lá está.
    /// </summary>
    private async Task FindUnreadCorujaAsync()
    {
        if (!AndroidReady || _report is not { } report || !InstallPlanner.OwnerUnread(report)) return;
        var id = _reportDeviceId!;
        if (!await CorujaActiveAsync(id) || !ReferenceEquals(report, _report)) return;
        _corujaActiveOn.Add(DeviceIds.Canonical(id) ?? id);
        if (InstallScreen.Visibility == Visibility.Visible) InstallScreen.SetPlan(CurrentInstallPlan());
    }

    /// <summary>Separador Instalar (ecrã 4) — Coruja e TV Bela.</summary>
    private void ShowInstall()
    {
        RedesignNav.SetReportAvailable(_report is not null);
        _zoneChecklistOpen = false;
        StopTelemetry();
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Visible;
        var installPlan = CurrentInstallPlan();
        InstallScreen.SetPlan(installPlan);
        InstallScreen.SetAccess(_config.GetShopToken() is not null);
        _ = UpdateCorujaCompatAsync(installPlan);
        _ = FindUnreadCorujaAsync();
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);
        RedesignNav.DeviceName = _report is not null ? DeviceStatePresenter.Build(_report).DeviceName : _current?.Label ?? "";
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
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        StopTelemetry();
        UpdateRedesignReport();
    }

    /// <summary>Checklist físico dentro do separador Estado — não é um separador novo.</summary>
    private void ShowZoneChecklist()
    {
        if (_busy) return;
        // SetReport repõe os campos a partir do relatório e perderia o rascunho.
        if (_zoneChecklistOpen) { ChecklistScreen.Focus(); return; }
        if (_current is not null && _report is not null && !MatchesReport)
        {
            UpdateSessionBar();
            return;
        }
        if (!EnsureChecklistReport() || _report is null) return;
        RedesignNav.SetReportAvailable(true);
        _zoneChecklistOpen = true;
        StopTelemetry();
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Visible;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        var family = _report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : "holepunch";
        ChecklistScreen.SetReport(_report, family);
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);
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
        StopTelemetry();
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Visible;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        var canApply = CanUseDevice && _current?.Kind == DeviceKind.Android;
        ResolverScreen.SetContext(_statePresentation, _report);
        ResolverScreen.SetPlan(ResolutionPlanner.Build(_report),
            _profile == UserProfile.Tecnico, canApply, _report is not null, _profile == UserProfile.Particular);
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);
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
        StopTelemetry();
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Visible;
        InstallScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);

        var previous = _report is null ? null : PreviousReportFor(_report);
        DeliveryScreen.SetPlan(_report is null
            ? new DeliveryPlan(false, null, DateTimeOffset.Now, [])
            : DeliveryPlanner.Build(_report, previous), _report is not null, _profile == UserProfile.Particular, _report);
        DeliveryScreen.PlayRepaired();
        if (_report is not null)
            RedesignNav.DeviceName = DeviceStatePresenter.Build(_report).DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "entregar";
        RedesignNav.Visibility = Visibility.Visible;
    }

    /// <summary>Resolve o scan anterior mais recente do mesmo número de série para comparação Antes vs Agora.</summary>
    private DeviceReport? PreviousReportFor(DeviceReport current)
    {
        if (current.Device.Serial is not { Length: > 0 } serial) return null;
        return DeliveryPlanner.IsPreviousForSameDevice(current, _reference)
            ? _reference
            : _history.ForSerial(serial)
                .LastOrDefault(p => DeliveryPlanner.IsPreviousForSameDevice(current, p));
    }

    /// <summary>Registo local e auditável da entrega — não finge fechar a ficha da loja.</summary>
    private void MarkDelivered()
    {
        if (_report is null) return;
        var now = DateTimeOffset.Now.LocalDateTime.ToString("dd-MM-yyyy HH:mm",
            CultureInfo.InvariantCulture);
        if (DeliveryPlanner.DeliveryDate(_report) is { } existing)
        {
            Log(L10n.F("delivery.already", existing));
            return;
        }
        var result = _history.MarkDelivered(_report, now);
        if (result != HistorySaveResult.Saved)
        {
            NotifyUser(L10n.T(result == HistorySaveResult.MissingScan ? "history.scan.missing" : "delivery.save.failed"));
            return;
        }
        SyncReportButtons();
        Log(L10n.F("delivery.marked", DeliveryPlanner.DeliveryDate(_report) ?? now));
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
        var quoteKey = ResolutionPlanner.QuoteKey(hardwareKey);
        var removed = _report.Results.ContainsKey(quoteKey);
        var result = _history.SaveQuoteItem(_report, hardwareKey,
            removed ? null : L10n.T(titleKey), removed ? null : L10n.T($"resolver.evidence.{hardwareKey}"));
        if (result != HistorySaveResult.Saved)
        {
            NotifyUser(L10n.T(result == HistorySaveResult.MissingScan ? "history.scan.missing" : "resolver.quote.unsaved"));
            return;
        }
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

    /// <summary>Abre a Bancada Técnica integrada dentro do shell do redesenho.</summary>
    private void ShowWorkbench(bool focusCompare = false)
    {
        // A bancada mexe no mesmo telemóvel em que o agente está a trabalhar.
        if (AssistantScreen.AgentActive || _scanReadingActive) return;
        if (WorkbenchScreen.Visibility != Visibility.Visible)
        {
            _workbenchReturnReport = _report is null ? null : new(_report);
            _workbenchReturnTab = RedesignNav.CurrentTab;
        }
        RedesignNav.SetReportAvailable(_report is not null);
        _zoneChecklistOpen = false;
        HomeScreen.Visibility = Visibility.Collapsed;
        StateScreen.Visibility = Visibility.Collapsed;
        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Visible;
        RedesignNav.SetPersonal(_profile == UserProfile.Particular);
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);
        if (_report is not null)
            RedesignNav.DeviceName = DeviceStatePresenter.Build(_report).DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "bancada";
        RedesignNav.Visibility = Visibility.Visible;
        SyncStageVisibility();
        SyncTelemetry();
        if (focusCompare) _manualTools = true;
        LayoutAssistant();
        if (focusCompare)
        {
            UpdateLayout();
            CompareCard.BringIntoView();
        }
        else WorkbenchScreen.ScrollToTop();
    }

    private void WorkbenchBack_Click(object sender, RoutedEventArgs e)
    {
        var sameReport = _workbenchReturnReport is null ? _report is null
            : _workbenchReturnReport.TryGetTarget(out var previous) && ReferenceEquals(previous, _report);
        var tab = sameReport ? _workbenchReturnTab : null;
        _workbenchReturnTab = null;
        _workbenchReturnReport = null;
        if (tab == "instalar") ShowInstall();
        else if (_report is not null && tab == "resolver") ShowResolver();
        else if (_report is not null && tab == "entregar") ShowDelivery();
        else ReturnToOverview();
    }

    private void ReturnToOverview()
    {
        ShowRedesign();
        // A ligação na Bancada ficou à espera. Também pode ter havido
        // um regresso intermédio a Instalar antes de chegar ao Início.
        if (_current is not null && HomeScreen.Visibility == Visibility.Visible) MaybeQueueAutoScan(_current);
    }

    /// <summary>Mostra Início até haver relatório; depois mostra o Estado do relatório atual.</summary>
    private void UpdateRedesignReport()
    {
        RedesignNav.SetReportAvailable(_report is not null);
        UpdateSessionBar();
        HomeScreen.SetTechnician(_profile == UserProfile.Tecnico);
        RedesignNav.SetPersonal(_profile == UserProfile.Particular);
        RedesignNav.SetTechnician(_profile == UserProfile.Tecnico);
        RedesignHeader.ShowClientAvailable = _report is not null && _profile != UserProfile.Particular;
        if (_report is null)
        {
            _statePresentation = null;
            RedesignNav.DeviceReading = "";
            SyncAssistantContext();
            SyncRedesignConnection();
            HomeScreen.Visibility = Visibility.Visible;
            StateScreen.Visibility = Visibility.Collapsed;
            ChecklistScreen.Visibility = Visibility.Collapsed;
            ResolverScreen.Visibility = Visibility.Collapsed;
            DeliveryScreen.Visibility = Visibility.Collapsed;
            InstallScreen.Visibility = Visibility.Collapsed;
            WorkbenchScreen.Visibility = Visibility.Collapsed;
            RedesignNav.CurrentTab = "estado";
            RedesignNav.Visibility = Visibility.Collapsed;
            return;
        }

        if (_zoneChecklistOpen)
        {
            HomeScreen.Visibility = Visibility.Collapsed;
            StateScreen.Visibility = Visibility.Collapsed;
            ChecklistScreen.Visibility = Visibility.Visible;
            WorkbenchScreen.Visibility = Visibility.Collapsed;
            RedesignNav.DeviceStatus = L10n.T("chk.title");
            RedesignNav.CurrentTab = "estado";
            RedesignNav.Visibility = Visibility.Visible;
            return;
        }

        ChecklistScreen.Visibility = Visibility.Collapsed;
        ResolverScreen.Visibility = Visibility.Collapsed;
        DeliveryScreen.Visibility = Visibility.Collapsed;
        InstallScreen.Visibility = Visibility.Collapsed;
        WorkbenchScreen.Visibility = Visibility.Collapsed;
        _statePresentation = DeviceStatePresenter.Build(_report);
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        var family = _report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : "holepunch";
        StateScreen.SetState(_statePresentation, DeviceAreasPresenter.Build(_report, _statePresentation),
            DeviceAreasPresenter.Identity(_report), Console.Text, _config.AttendantName, version,
            family, _profile == UserProfile.Tecnico);
        ShowWatchResult();
        StateScreen.ConfigureNext(_statePresentation, CanUseDevice, MatchesReport || _current is null, _profile,
            ResolutionPlanner.Build(_report).HasSteps);
        SyncAssistantContext();
        RedesignNav.DeviceReading = DeviceReadingText(_report);
        RedesignNav.DeviceName = _statePresentation.DeviceName;
        RedesignNav.DeviceStatus = ConnectedText();
        RedesignNav.CurrentTab = "estado";
        RedesignNav.Visibility = Visibility.Visible;
        // Com uma leitura a decorrer, o ecrã dela manda: o resultado antigo
        // com tudo bloqueado parecia um programa encravado.
        HomeScreen.Visibility = _scanReadingActive ? Visibility.Visible : Visibility.Collapsed;
        StateScreen.Visibility = _scanReadingActive ? Visibility.Collapsed : Visibility.Visible;
    }

    private string ConnectedText()
    {
        // O separador fala do aparelho DO RELATÓRIO. Quando esse aparelho sai
        // do USB (ou outro toma o lugar ativo), continuar a dizer «ligado»
        // era uma mentira que sobrevivia até alguém trocar de separador.
        if (_reportDeviceId is not null
            && (_current is null || !DeviceIds.Same(_reportDeviceId, _current.Id)))
            return L10n.T("state.device.disconnected");
        if (_report is not null && _reportDeviceId is null) return L10n.T("ux.saved");
        if (_current is { State: not "ready" } waiting)
            return L10n.T(waiting.State == "unauthorized" ? "connection.waiting" : "connection.detected");
        if (_current is null || _deviceConnectedSince is not { } since) return "";
        var minutes = Math.Max(0, (int)(DateTimeOffset.Now - since).TotalMinutes);
        return minutes == 0 ? L10n.T("state.connected.now") : L10n.F("state.connected.min", minutes);
    }

    /// <summary>Reflete ligar/desligar USB no Início e no separador já aberto.</summary>
    private void SyncRedesignConnection()
    {
        // Sempre, com ou sem relatório: durante a operação o canScan vai a
        // false (botão escondido enquanto o scan corre — certo), e é esta
        // mesma chamada depois do EndBusy que o traz de volta. Com a guarda
        // «só sem relatório» o botão de scan do Início morria no primeiro
        // scan e nunca mais aparecia.
        HomeScreen.SetDevice(_current?.Label, _current?.State == "ready" && !_busy, _current?.State,
            _current?.Kind, _current?.Id);
        // Sem aparelho ligado a repetição fica disponível: o «Repetir
        // diagnóstico» trata ele próprio do caso «nada ligado» — escondê-lo
        // aqui punha o relatório aberto sem saída quando o operador tirava
        // o cabo antes de repetir.
        StateScreen.ScanCapable = !_busy && (_current is null ||
            _current.State == "ready" && (_report is null || MatchesReport));
        if (RedesignNav.Visibility == Visibility.Visible)
            RedesignNav.DeviceStatus = ConnectedText();
    }

    /// <summary>
    /// «Repetir diagnóstico» é uma repetição DO relatório aberto — não um
    /// scan qualquer. Sem estas guardas o botão recolhia o aparelho errado
    /// em dois casos reais: outro aparelho ligado entretanto (o relatório
    /// aberto era substituído pelo scan de um telemóvel diferente, sem
    /// aviso) e o mesmo aparelho em fastboot/recovery (a recolha adb falhava
    /// e o relatório era substituído por uma leitura «sem resposta»). O
    /// diagnóstico de um aparelho NOVO tem o seu caminho próprio no Início.
    /// </summary>
    private void RescanFromState()
    {
        if (_current is null)
        {
            NotifyUser(L10n.T("connection.replug"));
            return;
        }
        if (_current.State != "ready")
        {
            Log(L10n.T("scan.rescan.notready"));
            return;
        }
        if (_report is not null && !MatchesReport)
        {
            UpdateSessionBar();
            return;
        }
        Scan_Click(ScanButton, new RoutedEventArgs());
    }

    private void MaybeQueueAutoScan(DetectedDevice device)
    {
        // O Início promete — e a maqueta depende — que ligar o cabo chega.
        // Uma tentativa por ligação física evita ciclar scans se o técnico
        // cancelar ou se a recolha falhar.
        if (!_autoScanAoLigar || WorkbenchScreen.Visibility == Visibility.Visible || HasInteractive || EntradaEmCurso) return;
        if (device.State != "ready" || _busy || _scanConsentOpen) return;
        // Um relatório aberto ou uma recuperação pendente exige uma escolha explícita.
        // A troca pedida no seletor já abriu a leitura ou guardou o relatório anterior.
        if (_report is not null || _interruptedScanId is not null) return;
        // A tentativa só se consome dentro do callback, com as guardas todas
        // revalidadas: consumir aqui fora e o callback correr já com a entrada
        // aberta (modal de consentimento/1.ª utilização entretanto) queimava
        // a única tentativa sem scan nenhum — e o scan adiado nunca arrancava.
        Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded && _current?.Id == device.Id && _current.State == "ready"
                && _report is null && _interruptedScanId is null && !_busy && !_scanConsentOpen
                && WorkbenchScreen.Visibility != Visibility.Visible && !HasInteractive && !EntradaEmCurso
                && _autoScanAttempted.Add(device.Id))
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
    /// Com dois monitores a janela nasce normal, a própria muda-se para o que
    /// não é o do técnico (ver CustomerWindow) e só lá é maximizada: maximizada
    /// à partida ficava presa ao primeiro. Com um só monitor abre logo maximizada.
    /// </summary>
    private static void PositionOnSecondMonitorIfPresent(Window window)
    {
        if (WindowMonitorHelper.Monitores().Count < 2) return;
        window.WindowState = WindowState.Normal;
        window.Loaded += (_, _) => window.WindowState = WindowState.Maximized;
    }

    private void ShowTodayDialog() => ShowHistory(todayOnly: true);
}
