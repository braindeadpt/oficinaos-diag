using System.Windows;
using System.Windows.Controls;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Presentation;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    /// <summary>
    /// Comando tipado com timeout — o telefone pode estar a dormir e três
    /// chamadas encadeadas bloqueavam a UI até ~10 s.
    /// </summary>
    private async Task<bool> RunDeviceAsync(string serial, DeviceCommand command)
    {
        try
        {
            var result = await _deviceExec.ExecuteAsync(serial, command, 10_000)
                .ConfigureAwait(false);
            return result.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Aviso do AdbTunnel quando o remove falha: o túnel pode continuar
    /// montado e o telefone fica a chegar a 127.0.0.1 sem ninguém à escuta.
    /// No OnClosing a UI está bloqueada à espera deste task — despachar
    /// para o dispatcher daria deadlock, por isso fora da UI o aviso vai
    /// só para o diag.log.
    /// </summary>
    private void WarnTunnelLeft(string msg)
    {
        if (Dispatcher.CheckAccess()) Log(msg);
        else OficinaDiag.Log.AppLog.Write(msg);
    }

    /// <summary>
    /// Limpeza síncrona e limitada para os sítios onde não se pode esperar
    /// (handler do resultado, fecho da app). Fire-and-forget deixava o
    /// `adb reverse` montado no telefone quando o processo saía primeiro.
    /// </summary>
    private void ClearReverseBlocking()
    {
        try { _tunnel.ClearAsync().Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { /* adb morto/timeout — nada a fazer */ }
    }

    /// <summary>Texto do header por estado — recovery/fastboot não são "detetado".</summary>
    private static string StatusFor(Devices.DetectedDevice d) => d.Mode switch
    {
        Devices.DeviceMode.AndroidUnauthorized => L10n.F("status.unauthorized", d.Label),
        Devices.DeviceMode.AndroidRecovery => L10n.F("status.recovery", d.Label),
        Devices.DeviceMode.AndroidSideload => L10n.F("status.sideload", d.Label),
        Devices.DeviceMode.Fastboot => L10n.F("status.fastboot", d.Label),
        Devices.DeviceMode.MtkBrom => L10n.F("status.brom", d.Label),
        Devices.DeviceMode.QualcommEdl => L10n.F("status.edl", d.Label),
        Devices.DeviceMode.SamsungOdin => L10n.F("status.odin", d.Label),
        Devices.DeviceMode.IosDfu => L10n.F("status.dfu", d.Label),
        Devices.DeviceMode.IosRecovery => L10n.F("status.iosrecovery", d.Label),
        _ => L10n.F("status.detected", d.Label),
    };

    private void AttachDevice(Devices.DetectedDevice d)
    {
        // Rearme da tentativa automática só quando a ausência foi real: menos
        // de ~8 s fora é reenumeração/transporte, não uma ligação nova —
        // e uma tentativa nova sem cabo mexido era scan/consentimento do nada.
        var canonicoAttach = DeviceIds.Canonical(d.Id) ?? d.Id;
        if (_autoScanDetachedUtc.TryGetValue(canonicoAttach, out var detachedUtc))
        {
            _autoScanDetachedUtc.Remove(canonicoAttach);
            if (DateTimeOffset.UtcNow - detachedUtc > TimeSpan.FromSeconds(8))
            {
                _autoScanAttempted.Remove(canonicoAttach);
                _autoScanAttempted.Remove(canonicoAttach + "!");
                // Voltou depois de sair mesmo: a leitura antiga já pode não valer.
                _outdatedReadings.Add(canonicoAttach);
            }
        }
        var existing = _devices.FirstOrDefault(x => x.Id == d.Id);
        if (existing is not null) _devices[_devices.IndexOf(existing)] = d; // label/estado atualiza
        else _devices.Add(d);
        SyncSelector();
        // Um segundo telemóvel ligado não rouba a bancada de quem lá está —
        // mas roubar a uma bancada MORTA não é roubar: uma entrada fantasma
        // do adb (qualquer processo numa porta de emulador vira
        // `emulator-NNNN offline`) que chegue primeiro não pode condenar o
        // telemóvel real que aparece a seguir, senão o operador fica a olhar
        // para um «Android (offline)» que não é o aparelho dele e o scan
        // automático nunca arranca. A regra vive no DevicePick.
        if (_current?.Id == d.Id) SelectDevice(d, announce: false);
        else if (DevicePick.ShouldTakeBench(_current, d, HeldDevice)) SelectDevice(d, announce: _current is not null);
        UpdateSessionBar();
    }

    private void DetachDevice(Devices.DetectedDevice d)
    {
        // A tentativa automática é por LIGAÇÃO, não uma vez por vida da app:
        // se o scan falhar/for cancelado e o cabo voltar, o Início tem de
        // poder cumprir outra vez a promessa de começar sozinho. Um scan
        // concluído continua bloqueado pelo _reportDeviceId — não há ciclo.
        // O rearme NÃO é imediato: fica marcada a hora da saída e quem decide
        // é o Attach — uma reenumeração transitória do adb (ou uma troca de
        // transporte) resolve-se em segundos e não pode disparar scan novo
        // nem consentimento sem o técnico ter mexido no cabo.
        var canonico = DeviceIds.Canonical(d.Id) ?? d.Id;
        _autoScanDetachedUtc[canonico] = DateTimeOffset.UtcNow;
        var existing = _devices.FirstOrDefault(x => x.Id == d.Id);
        if (existing is not null) _devices.Remove(existing);
        SyncSelector();
        // Só o aparelho ativo manda no estado.
        if (_current?.Id != d.Id) { UpdateSessionBar(); return; }
        // Fica outro ligado? Passa-se para ele em vez de deixar a bancada morta.
        var next = NextDevice();
        SelectDevice(next, announce: next is not null);
    }

    private string? HeldDevice => _agentStop is null ? null : _reportDeviceId;

    private Devices.DetectedDevice? NextDevice()
    {
        var free = _devices.Where(x => DevicePick.ShouldTakeBench(null, x, HeldDevice)).ToList();
        return free.FirstOrDefault(x => x.State == "ready") ?? free.FirstOrDefault();
    }

    private void DeviceSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_busy) return;
        if (DeviceSelector.SelectedItem is not Devices.DetectedDevice d) return;
        if (_current?.Id == d.Id) return;
        SwitchToDevice(d);
    }

    /// <summary>O seletor só aparece quando há mais do que um aparelho.</summary>
    private void SyncSelector()
    {
        DeviceSelector.Visibility = _devices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_current is not null)
            DeviceSelector.SelectedItem = _devices.FirstOrDefault(x => x.Id == _current.Id);
    }

    /// <summary>Aplica o dispositivo ativo e o que ele permite fazer.</summary>
    private void SelectDevice(Devices.DetectedDevice? d, bool announce)
    {
        ObserveScanDeviceChange(d);
        var sameDevice = d is not null && DeviceIds.Same(_current?.Id, d.Id);
        if (!sameDevice) ChangeQuestionDevice(_current?.Id, d?.Id);
        if (!sameDevice && _current is not null)
        {
            InstallScreen.ClearSession();
            CloseCustomerView();
            StopPhoneTest();
            _opCts?.Cancel();
        }
        _current = d;
        if (!sameDevice)
            _deviceConnectedSince = d is null ? null : DateTimeOffset.Now;
        UpdateSessionBar();
        if (_statePresentation is not null)
            StateScreen.ConfigureNext(_statePresentation, CanUseDevice, MatchesReport || _current is null, _profile,
                ResolutionPlanner.Build(_report).HasSteps);
        SyncAssistantContext();
        if (ResolverScreen.Visibility == Visibility.Visible) ShowResolver();
        var busy = _busy;
        // O espelho é Android-only e precisa de OS completo — a regra vive
        // no partial Mirror para o estado «a correr» também a respeitar.
        SyncMirrorButton();
        if (announce && d is not null) Log(L10n.F("log.devswitch", d.Label));
        if (d is null)
        {
            StatusText.Text = L10n.T("status.watching");
            StopTelemetry();
            TestButton.IsEnabled = false;
            BenchButton.IsEnabled = false;
            PerfButton.IsEnabled = false;
            DeepButton.IsEnabled = false;
            AppsButton.IsEnabled = false;
            MaintenanceButton.IsEnabled = false;
            ScanButton.IsEnabled = !busy; // permite tentar mesmo sem evento
            SyncStageVisibility();
            SyncRedesignConnection();
            return;
        }

        StatusText.Text = StatusFor(d);
        // Sem OS completo (recovery/sideload/bootloader/sem autorização) não há
        // scan, teste no ecrã nem bancada de potência — o resto continua vivo.
        var ready = d.State == "ready";
        ScanButton.IsEnabled = ready && !busy;
        TestButton.IsEnabled = ready && !busy;
        BenchButton.IsEnabled = ready && !busy;
        // O perfil de desempenho serve Android e iOS — métricas que a
        // plataforma não expõe saem skipped, nunca falha inventada.
        PerfButton.IsEnabled = ready && !busy;
        // Gestor de apps: Android via adb, iOS via ideviceinstaller —
        // os dois precisam do sistema completo, não de recovery/sideload.
        var appsCapable = ready && d.Kind is DeviceKind.Android or DeviceKind.Ios;
        AppsButton.IsEnabled = appsCapable && !busy;
        // Limpeza/otimização é Android-only (comandos pm/am/settings) e precisa
        // do sistema completo — recovery/sideload não a têm.
        MaintenanceButton.IsEnabled = ready && !busy && d.Kind == DeviceKind.Android;
        // O relatório completo é do Android; o iPhone já traz as falhas na leitura normal.
        DeepButton.IsEnabled = MaintenanceButton.IsEnabled;
        SyncTelemetry();
        SyncStageVisibility();
        SyncRedesignConnection();
        MaybeQueueAutoScan(d);
    }

    private string? _telemetryDeviceId;

    private void StopTelemetry()
    {
        var cts = _telemetryCts;
        _telemetryCts = null;
        _telemetryDeviceId = null;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        TelemetryText.Text = "";
    }

    /// <summary>
    /// A telemetria viva só corre enquanto a Bancada Técnica está aberta.
    /// Nos restantes ecrãs não faz polling USB de 4 em 4 s para um controlo oculto.
    /// </summary>
    private void SyncTelemetry()
    {
        if (WorkbenchScreen.Visibility == Visibility.Visible && _current is { State: "ready" } d)
        {
            if (_telemetryCts is null || !DeviceIds.Same(_telemetryDeviceId, d.Id))
                StartTelemetry(d);
        }
        else
        {
            StopTelemetry();
        }
    }

    /// <summary>
    /// Poll de telemetria a cada 4s enquanto o dispositivo está ligado na bancada —
    /// pausa durante scan/testes para não colidir com as leituras do coletor.
    /// </summary>
    private void StartTelemetry(DetectedDevice d)
    {
        StopTelemetry();
        var cts = _telemetryCts = new CancellationTokenSource();
        _telemetryDeviceId = d.Id;
        // Token (não o source) é seguro de tocar depois de Dispose — evita
        // ObjectDisposedException na volta do loop quando o source morre.
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (_current?.Id == d.Id && !_busy)
                        {
                            var t = d.Kind == DeviceKind.Android
                                ? await new AndroidCollector(_adbPath).ProbeAsync(d.Id.TrimEnd('!'))
                                : await new IosCollector().ProbeAsync(d.Id);
                            if (token.IsCancellationRequested) break;
                            var text = FormatTelemetry(t);
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (!token.IsCancellationRequested) TelemetryText.Text = text;
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        // Log() escreve na UI — chamado da thread de fundo
                        // lançava outra exceção e matava o ciclo de leitura.
                        try
                        {
                            await Dispatcher.InvokeAsync(() => Log(L10n.F("log.err", ex.Message)));
                        }
                        catch { /* janela a fechar — perder uma linha de log é benigno */ }
                    }
                    try { await Task.Delay(4000, token); } catch { return; }
                }
            }
            finally { cts.Dispose(); }
        });
    }

    private static string FormatTelemetry(LiveTelemetry? t)
    {
        if (t is null) return "";
        var parts = new List<string>();
        if (t.Milliamps is { } mA)
            parts.Add($"{(t.Charging == true ? "+" : t.Charging == false ? "-" : "")}{Math.Abs(mA)} mA");
        if (t.Volts is { } v) parts.Add($"{v:0.00}V");
        if (t.TempC is { } c) parts.Add($"{c:0.#}°C");
        if (t.Percent is { } p) parts.Add($"batt {p}%");
        return string.Join(", ", parts);
    }
}
