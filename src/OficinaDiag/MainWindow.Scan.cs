using System.Windows;
using System.Windows.Media;
using OficinaDiag.Devices;
using OficinaDiag.Grading;
using OficinaDiag.Health;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Views;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    private ScanConsentDialog? _scanConsentPanel;

    internal Task<bool> OpenScanConsent()
    {
        if (_scanConsentPanel is not null) return Task.FromResult(false);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new ScanConsentDialog(_profile);
        var previousFocus = System.Windows.Input.Keyboard.FocusedElement;
        _scanConsentPanel = dialog;
        try { ScanConsentHost.Content = dialog.TakePanelContent(); }
        catch
        {
            _scanConsentPanel = null;
            ScanConsentHost.Content = null;
            ScanConsentOverlay.Visibility = Visibility.Collapsed;
            dialog.ReleaseUnused();
            throw;
        }
        void Finish(bool accepted)
        {
            if (_scanConsentPanel != dialog) return;
            Closed -= OwnerClosed;
            ScanConsentHost.Content = null;
            ScanConsentOverlay.Visibility = Visibility.Collapsed;
            _scanConsentPanel = null;
            try
            {
                if (IsLoaded && previousFocus is not null) System.Windows.Input.Keyboard.Focus(previousFocus);
            }
            finally { completion.TrySetResult(accepted); }
        }
        void OwnerClosed(object? sender, EventArgs e) => dialog.CancelPanel();
        dialog.PanelClosed += Finish;
        Closed += OwnerClosed;
        ScanConsentOverlay.Visibility = Visibility.Visible;
        System.Windows.Input.KeyboardNavigation.SetTabNavigation(ScanConsentHost,
            System.Windows.Input.KeyboardNavigationMode.Cycle);
        System.Windows.Input.KeyboardNavigation.SetControlTabNavigation(ScanConsentHost,
            System.Windows.Input.KeyboardNavigationMode.Cycle);
        ScanConsentHost.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
        return completion.Task;
    }
    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        // O pedido da Bancada é desta leitura: se ela não acabar, volta para a
        // caixa. Não passa para a seguinte, que pode ser de outro telemóvel.
        var question = _askAfterReading;
        _askAfterReading = null;
        try
        {
            await ReadPhoneAsync(() =>
            {
                if (question is null) return;
                AskAssistant(question);
                question = null;
            });
        }
        finally
        {
            if (question is not null && WorkbenchQuestion.Text.Length == 0) WorkbenchQuestion.Text = question;
        }
    }

    private async Task ReadPhoneAsync(Action onCompleted)
    {
        // No harness o dispatcher é partilhado por várias janelas e um scan
        // adiado pode aterrar depois do Close; em produção basta uma janela
        // secundária viva para o mesmo acontecer. Um consentimento sem dono
        // válido rebenta antes de perguntar seja o que for.
        if (!IsLoaded) return;
        // Um scan novo invalida o antes/depois aberto: a coluna «Agora» do
        // painel continuaria a mostrar o scan anterior — a prova da reparação
        // tinha dados viciados das duas colunas.
        CompareHost.Content = null;
        if (_busy || _scanConsentOpen || BusyBar.Visibility == Visibility.Visible) return;
        // A primeira utilização/consentimento técnico é uma sobreposição na
        // mesma janela, não um diálogo modal — os botões do shell continuam
        // na ordem de tabulação e o Tab chegava ao «Começar diagnóstico»
        // atrás dela. O arranque automático já respeitava a entrada; o
        // manual passa a respeitar também.
        if (EntradaEmCurso || !LeaveInspection()) return;
        if (_current is null)
        {
            Log(L10n.T("log.nodev"));
            return;
        }
        // O kind é capturado com o id: se o aparelho mudar durante o
        // pedido de consentimento (Android desligado, iPhone passa a
        // ativo), o scan continua a recolher o aparelho CERTO — ler o
        // _current depois do prompt recolhia iOS com serial Android.
        var scannedId = _current.Id;
        var scannedKind = _current.Kind;
        var scannedLabel = _current.Label;
        using var recoveryWatch = WatchScanRecovery(scannedId);
        // Tanto o clique manual como o arranque automático consomem a tentativa
        // desta ligação. Ao cancelar, EndBusy sincroniza o seletor e não deve
        // voltar a abrir o consentimento. O botão manual continua disponível.
        _autoScanAttempted.Add(scannedId);
        // Auditoria de segurança das apps é Pro (decisão do dono): sem
        // token Pro na máquina o scan gratuito não a corre.
        var securityAudit = _config.GetShopToken() is not null;
        // Consentimento explícito por scan: o bugreport tem dados
        // pessoais do dono do telefone — só com um "sim" claro é que a
        // contagem profunda de crashes corre (e daí saem só contagens).
        // O prompt corre ANTES do busy: caso contrário a UI dizia «a recolher»
        // enquanto estava apenas parada à espera da resposta do operador.
        var bugreportConsent = false;
        ScanProgressPresenter? scanPresenter = null;
        if (scannedKind == DeviceKind.Android)
        {
            // Mesmo quando o arranque veio do Estado/Resolver, a leitura passa
            // a ser o conteúdo principal — a barra fina no rodapé sozinha era
            // o «parece bloqueado» que o dono reportou.
            // A bancada também: ficava desenhada por cima da leitura.
            WorkbenchScreen.Visibility = Visibility.Collapsed;
            StopTelemetry();
            StateScreen.Visibility = Visibility.Collapsed;
            ChecklistScreen.Visibility = Visibility.Collapsed;
            ResolverScreen.Visibility = Visibility.Collapsed;
            DeliveryScreen.Visibility = Visibility.Collapsed;
            InstallScreen.Visibility = Visibility.Collapsed;
            HomeScreen.Visibility = Visibility.Visible;
            RedesignNav.Visibility = _report is null ? Visibility.Collapsed : Visibility.Visible;
            _scanReadingActive = true;
            // O conteúdo passa já a «a ler»: mesmo que o operador demore no
            // consentimento, nunca fica a olhar para «Ligue o telemóvel»
            // com um aparelho detetado. O passo do bugreport entra na lista
            // depois do «sim» — antes disso ainda não é uma leitura autorizada.
            scanPresenter = new ScanProgressPresenter(_current.Label,
                AndroidCollector.PlanSteps(securityAudit, bugreportConsent: false), withBugreport: false,
                _profile == UserProfile.Tecnico);
            HomeScreen.ShowScanProgress(scanPresenter.Start(DateTimeOffset.UtcNow));
            _scanConsentOpen = true;
            // Qualquer saída antecipada depois de mostrar «a ler» tem de o
            // desfazer: a janela pode até já não existir, mas em harness e
            // em reutilizações futuras o estado não pode ficar preso.
            void AbandonarLeitura()
            {
                HomeScreen.HideScanProgress();
                _scanReadingActive = false;
            }
            try
            {
                if (!IsLoaded) { AbandonarLeitura(); return; }
                bugreportConsent = await OpenScanConsent();
            }
            catch (InvalidOperationException) when (!IsLoaded)
            {
                AbandonarLeitura();
                return;
            }
            finally { _scanConsentOpen = false; }
            // Fechar a janela com o consentimento aberto também fecha o
            // diálogo, mas a continuação do clique ainda corria sobre controlos
            // já descarregados. Sem scan não há decisão a consumir — sai-se já.
            if (!IsLoaded) { AbandonarLeitura(); return; }
            scanPresenter = new ScanProgressPresenter(scannedLabel,
                AndroidCollector.PlanSteps(securityAudit, bugreportConsent), bugreportConsent,
                _profile == UserProfile.Tecnico, scannedId);
            HomeScreen.ShowScanProgress(scanPresenter.Start(DateTimeOffset.UtcNow));
        }
        // O diálogo modal bombeia o dispatcher sem bloquear os outros botões:
        // se outra operação arrancou entretanto (teste no ecrã, bancada, ou
        // um scan automático que já estava na fila), este scan não lhe
        // sobrescreve o estado nem corre em paralelo com ela.
        if (!IsLoaded) return;
        if (_busy || BusyBar.Visibility == Visibility.Visible)
        {
            HomeScreen.HideScanProgress();
            _scanReadingActive = false;
            ShowRedesign();
            return;
        }
        // O consentimento é modal mas a janela continua a processar as
        // notificações USB. Se o aparelho foi trocado/desligado com o diálogo
        // aberto, recolher o ID capturado produzia um relatório «sem
        // resposta» que substituía o diagnóstico do aparelho NOVO entretanto
        // ligado — e o scan automático deste ficava gasto. Aborta-se a
        // recolha do aparelho que já cá não está e reavalia-se o atual.
        if (recoveryWatch.Lost || _current?.State != "ready" || !DeviceIds.Same(_current.Id, scannedId))
        {
            Log(L10n.T("scan.consent.devswap"));
            HomeScreen.HideScanProgress();
            _scanReadingActive = false;
            ShowRedesign();
            if (_current is not null) MaybeQueueAutoScan(_current);
            return;
        }

        ClearScanRecovery();
        BeginBusy(L10n.T("busy.scan"), cancellable: true);
        _scanProgressPresenter = scanPresenter;
        _scanControl = scannedKind == DeviceKind.Android ? new AndroidScanControl() : null;
        var scanStartedAt = DateTimeOffset.UtcNow;
        var completed = false;
        var phoneAt = Rect.Empty;
        Log(L10n.T("log.scan.run"));
        try
        {
            // Os WaitForExit dentro dos coletores são síncronos — sem o
            // Task.Run cada chamada adb bloqueava a UI thread e a janela
            // congelava durante o scan inteiro.
            var ct = _opCts?.Token ?? CancellationToken.None;
            // Cada scan ganha uma geração: os eventos que chegarem atrasados
            // de uma operação anterior são descartados em vez de pintarem o
            // rodapé desta (o dispatcher não garante ordem de entrega vs EndBusy).
            var geracao = ++_scanProgressGeneration;
            var progress = new Progress<AndroidScanProgress>(
                ponto => { if (geracao == _scanProgressGeneration) UpdateScanProgress(ponto); });
            var fresh = scannedKind == DeviceKind.Android
                ? await Task.Run(() => new AndroidCollector(_adbPath, securityAudit, bugreportConsent,
                        _scanControl, new ScanFailurePrompt(this))
                    .CollectAsync(scannedId.TrimEnd('!'), ct, progress))
                : await Task.Run(() => new IosCollector().CollectAsync(scannedId, ct));
            ct.ThrowIfCancellationRequested();
            if (recoveryWatch.Lost || _current?.Id != scannedId) return;
            // O scan substitui o relatório mas há resultados que ele não
            // volta a produzir — checklist manual, teste no ecrã e bancada.
            // PreserveManualFrom copia só esses: arrastar chaves USB/
            // derivadas (root, battery.swap) de um scan anterior falseava
            // a nova recolha (aviso obsoleto mantinha o grau limitado).
            if (_report is not null && DeviceIds.Same(_reportDeviceId, scannedId))
            {
                fresh.PreserveManualFrom(_report);
            }
            else if (_report is not null && _reportDeviceId is null && _report.HasManualData())
            {
                // Checklist/serviço/notas feitos sem USB não têm
                // identificador — não se assume que são do aparelho que
                // acabou de ligar: o técnico confirma antes de copiar os
                // dados manuais para o scan novo.
                var nome = DeviceCaption.Label(
                    DeviceNames.Full(fresh.Device) is { Length: > 0 } deviceName ? deviceName : scannedLabel, scannedId);
                var resp = AppConfirmDialog.YesNoCancel(this, L10n.F("scan.manual.prompt", nome),
                    L10n.T("scan.manual.title"));
                if (resp == MessageBoxResult.Cancel)
                {
                    Log(L10n.T("scan.manual.abort"));
                    return; // o finally repõe os botões — relatório e dados ficam
                }
                if (resp == MessageBoxResult.Yes)
                    fresh.PreserveManualFrom(_report);
                else
                    Log(L10n.T("scan.manual.discard"));
            }
            // Veio de outro aparelho aberto: completa com o que este já tinha.
            if (!DeviceIds.Same(_reportDeviceId, scannedId) && SavedReading(scannedId) is { } earlier) fresh.PreserveManualFrom(earlier);
            ct.ThrowIfCancellationRequested();
            if (recoveryWatch.Lost || _current?.Id != scannedId) return;
            CloseCustomerView();
            StopPhoneTest();
            _notice = null;
            // Medido antes de o resumo tomar o lugar do ecrã de leitura.
            phoneAt = HomeScreen.PhoneBounds(this);
            if (!DeviceIds.Same(_reportDeviceId, scannedId))
            {
                InstallScreen.ClearSession();
                _reference = null;
            }
            _verifyReport = null;
            KeepReading();
            _readings.Remove(DeviceIds.Canonical(scannedId) ?? scannedId); // a que fica aberta é a nova
            _report = fresh;
            _reportDeviceId = scannedId;
            ForgetCoruja(scannedId); // manda a leitura nova
            // O parecer de IA era do relatório anterior — só se invalida
            // quando a substituição acontece mesmo: um Cancel no aviso de
            // dados manuais (ou um erro na recolha) não o pode apagar, senão
            // o envio à loja ia sem ele.
            _lastAiReport = null;

            // iOS: o serial da célula não se repete — se mudou desde a última
            // visita, a bateria foi trocada e isso tem de ficar no relatório.
            // TEM de correr ANTES do _history.Add abaixo: depois de gravado, o
            // scan compararia consigo próprio e a nota nunca aparecia.
            if (_report.Results.TryGetValue("battery.serial", out var batSerial)
                && _history.BatterySwappedSince(_report.Device.Serial ?? "", batSerial.Value) is { } swapped)
                _report.Set("battery.swap", "info", swapped,
                    "série da célula diferente do scan anterior deste aparelho");

            var scanFailed = _report.Results.TryGetValue("scan", out var scanMeta)
                && scanMeta.Status == "fail";

            ResultsList.ItemsSource = ResultRowsView(_report);

            if (_scanProgressPresenter is not null)
                HomeScreen.UpdateScanProgress(_scanProgressPresenter.Finish(DateTimeOffset.UtcNow));
            if (scanFailed)
            {
                var detail = scanMeta?.Detail ?? scanMeta?.Value ?? L10n.T("status.fail");
                _notice = L10n.F("log.err", detail);
                ApplyGrade(persistHistory: false);
                Log(_notice);
            }
            else
            {
                var elapsedMinutes = Math.Max(1,
                    (int)Math.Ceiling((DateTimeOffset.UtcNow - scanStartedAt).TotalMinutes));
                _notice = L10n.F("scan.completed.notice", elapsedMinutes);
                var grade = ApplyGrade(persistHistory: false);
                // histórico guarda o scan já com grau — o antes/depois mostra-o na lista
                _history.Add(_report);
                if (scanMeta?.Status == "warn")
                    Log(L10n.F("log.scan.partial", grade!.TestedCount, grade.TotalTests,
                        scanMeta.Detail ?? scanMeta.Value ?? ""));
                else
                    Log(L10n.F("log.scan.done", grade!.TestedCount, grade.TotalTests));
                // O re-scan criou a referência que faltava — o aviso de «sem
                // scans anteriores» na etapa ③ ficava desatualizado até ao
                // próximo clique em Comparar.
                VerificarStatus.Text = "";
                completed = true;
            }
        }
        catch (Exception ex) when (recoveryWatch.Lost && ex is OperationCanceledException or System.IO.IOException)
        {
            // A sessão já explica a interrupção. Não deixar um aviso de
            // cancelamento pendente para o aparelho que entrar a seguir.
            Log(L10n.T("phase2.reconnect"));
        }
        catch (OperationCanceledException) { NotifyUser(L10n.T("busy.cancelled")); }
        catch (Exception ex) { NotifyUser(L10n.F("log.err", ex.Message)); }
        finally { EndBusy(); }
        if (completed)
        {
            StateScreen.PlayReveal(phoneAt, this);
            onCompleted();
            _ = LookForCorujaAsync();
        }
    }

    private bool ResolveScanFailure(AndroidScanFailureDecision decision)
    {
        TaskCompletionSource<AndroidScanFailureDecision>? pending;
        lock (_scanFailureDecisionGate)
        {
            pending = _scanFailureDecision;
            _scanFailureDecision = null;
        }
        return pending?.TrySetResult(decision) == true;
    }

    /// <summary>Implementação WPF da decisão de falha — o coletor espera fora da UI thread.</summary>
    private sealed class ScanFailurePrompt : IAndroidScanFailureHandler
    {
        private readonly MainWindow _owner;

        public ScanFailurePrompt(MainWindow owner) => _owner = owner;

        public async Task<AndroidScanFailureDecision> ResolveAsync(
            AndroidScanStepFailure failure, CancellationToken cancellationToken)
        {
            var decision = new TaskCompletionSource<AndroidScanFailureDecision>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            // O registo é síncrono e fora do dispatcher: enquanto o coletor
            // espera, o scan não pode terminar — logo não há janela em que um
            // clique ou o EndBusy procurem um TCS ainda por publicar.
            lock (_owner._scanFailureDecisionGate)
            {
                _owner._scanFailureDecision?.TrySetResult(AndroidScanFailureDecision.Skip);
                _owner._scanFailureDecision = decision;
            }
            using var cancelled = cancellationToken.Register(() =>
                decision.TrySetResult(AndroidScanFailureDecision.Skip));
            return await decision.Task;
        }
    }

    /// <summary>
    /// Recomputa o grau A–D sempre que o relatório ganha dados (scan, SCAN+,
    /// teste no ecrã, checklist) — o veredicto vai para o log e para o HTML.
    /// </summary>
    private GradeResult? ApplyGrade(bool persistHistory = true)
    {
        if (_report is null) return null;
        var g = Grader.Apply(_report);
        // Health score 0–100 — derivado como o grau: recalcula-se sempre que
        // o relatório ganha dados (scan, teste no ecrã, bancada, checklist).
        var h = HealthScore.Apply(_report);
        // Dados manuais gravam-se depois do scan: sincroniza a entrada de
        // histórico (o antes/depois não pode perder o perfil do "antes") e
        // invalida o parecer de IA — foi escrito para os checks de então e
        // não pode viajar no envio à loja como se fosse actual.
        if (persistHistory) _history.Update(_report);
        _lastAiReport = null;
        RefreshResults();
        Log(L10n.F("log.grade", g.Grade, g.Verdict));
        if (h.Score is { } hs)
            Log(L10n.F("log.health", hs, L10n.T(h.BandL10nKey)));
        return g;
    }

    /// <summary>Checklist físico — o que o USB não vê; entra no relatório e no grau.</summary>
    private void Checklist_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureChecklistReport() || _report is null) return;
        var dlg = new ChecklistDialog(_report) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        ApplyGrade();
        SyncReportButtons();
        NotifyUser(L10n.T("log.checklist.saved"));
    }

    /// <summary>
    /// Garante o relatório certo para uma inspeção física. Sem scan ela é
    /// válida — telemóvel que não fala por USB — mas nunca pode escrever no
    /// relatório de outro aparelho ligado antes.
    /// </summary>
    private bool EnsureChecklistReport()
    {
        if (_report is null)
        {
            _report = new DeviceReport
            {
                Platform = _current?.Kind == DeviceKind.Ios ? "ios" : "android",
                Device = { Serial = _current?.Id?.TrimEnd('!') },
            };
            _reportDeviceId = _current?.Id;
            return true;
        }
        if (_current is not null && _reportDeviceId is not null
            && !DeviceIds.Same(_reportDeviceId, _current.Id))
        {
            NotifyUser(L10n.T("log.device.mismatch"));
            return false;
        }
        return true;
    }

    /// <summary>Antes/depois — compara o relatório atual com um scan anterior do mesmo serial.</summary>
    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var serial = _report.Device.Serial;
        if (string.IsNullOrWhiteSpace(serial))
        {
            NotifyUser(L10n.T("log.cmp.noserial"));
            return;
        }
        // O scan atual também está no histórico — exclui-o por timestamp.
        var previous = _history.ForSerial(serial)
            .Where(p => p.CollectedAt != _report.CollectedAt)
            .ToList();
        if (previous.Count == 0)
        {
            Log(L10n.T("log.cmp.none"));
            VerificarStatus.Text = L10n.T("verificar.noscans");
            return;
        }
        VerificarStatus.Text = "";
        // O compare fica inline na secção de comparação da Bancada Técnica dentro do redesenho.
        CompareHost.Content = new ComparePanel(_report, previous);
        ShowWorkbench(focusCompare: true);
    }

    private void RefreshResults()
    {
        UpdateHomeFooter();
        UpdateRedesignReport();
        if (_report is null) return;
        ResultsList.ItemsSource = ResultRowsView(_report);
        ShowHealth();
        SyncReportButtons();
    }

    /// <summary>
    /// Linha de saúde junto ao cabeçalho dos resultados — percentagem +
    /// etiqueta L10n ("SAÚDE 87/100 — Saudável"), cor pela faixa. Corre em
    /// RefreshResults: troca de idioma/tema reaplica o texto sem recalcular.
    /// </summary>
    private void ShowHealth()
    {
        var h = HealthScore.Compute(_report!);
        if (h.Score is not { } s)
        {
            HealthText.Visibility = Visibility.Collapsed;
            return;
        }
        HealthText.Text = L10n.F("health.summary", s, L10n.T(h.BandL10nKey));
        HealthText.Foreground = (Brush)Application.Current.FindResource(
            h.Band switch
            {
                HealthBand.Healthy => "SuccessTextBrush",
                HealthBand.Fair => "WarnBrush",
                _ => "FailBrush",
            });
        HealthText.Visibility = Visibility.Visible;
    }
}
