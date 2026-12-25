using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OficinaDiag.Cloud;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Profiles;
using OficinaDiag.Reports;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    private bool _sendBusy;

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null || _sendBusy || _busy) return;
        var sending = _report;
        // O relatório pode ser de outro aparelho — trocar de telemóvel na
        // bancada não invalida o scan anterior, e em DFU/EDL nunca há scan
        // novo. O envio identifica sempre o aparelho do relatório; se não
        // bater no ativo, exige confirmação explícita. Não se apaga o
        // relatório: em modos de firmware o mesmo aparelho apresenta outro
        // identificador USB e um falso mismatch é a norma, não a exceção.
        var mismatch = !Devices.DeviceIds.Same(_reportDeviceId, _current?.Id);
        var identidade = Devices.DeviceNames.Full(_report.Device);
        if (!string.IsNullOrWhiteSpace(_report.Device.Serial))
            identidade += $", {_report.Device.Serial}";
        var dlg = new SendDialog(_report.Purpose, identidade, mismatch) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!ReferenceEquals(sending, _report)) return;
        NotifyUser(L10n.F("log.send.start", dlg.ShopCode));
        _sendBusy = true;
        // Sincroniza nos dois sentidos: um envio explícito como "reparação"
        // limpa o "sale" que o checklist possa ter deixado.
        _report.Purpose = dlg.Purpose == "sale" ? "sale" : null;
        try
        {
            var (ok, msg) = await _cloud.SendToShopAsync(
                dlg.ShopCode, _report, dlg.CustomerName, dlg.CustomerPhone, dlg.CustomerEmail,
                _lastAiReport, dlg.Purpose, Fila);
            // "Ficou em fila" não é um falhanço para o técnico: o relatório sai
            // quando a rede voltar, e não deve aparecer com um "!" à frente.
            if (ReferenceEquals(sending, _report)) NotifyUser(ok || msg == L10n.T("cloud.send.queued")
                ? $"{msg}"
                : L10n.F("log.send.fail", msg));
            if (!ok) _ = DrenarFilaAsync();
        }
        catch (Exception ex) { NotifyUser(L10n.F("log.send.fail", ex.Message)); }
        finally { _sendBusy = false; SyncReportButtons(); }
    }

    private async void LogSend_Click(object sender, RoutedEventArgs e)
    {
        LogButton.IsEnabled = false;
        Log(L10n.T("log.log.sending"));
        try
        {
            var sent = await SendSupportLogAsync(null);
            if (!sent) Log(L10n.F("log.log.fail", "—"));
        }
        finally { LogButton.IsEnabled = true; }
    }

    /// <summary>
    /// Envia a cauda do registo da app à Cloud para o suporte — a mesma
    /// preparação do botão «enviar registo» (rotação, DPAPI, corte de 200k),
    /// com um contexto extra opcional no topo (por exemplo o erro da
    /// instalação). Devolve verdade quando a Cloud aceitou.
    /// </summary>
    private async Task<bool> SendSupportLogAsync(string? extraContext)
    {
        try
        {
            var path = OficinaDiag.Log.AppLog.FilePath;
            if (!File.Exists(path) && extraContext is null) { Log(L10n.T("log.log.none")); return false; }
            var tail = "";
            if (File.Exists(path))
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                {
                    tail = await sr.ReadToEndAsync();
                }
                // Após uma rotação o histórico recente está em diag.log.1 —
                // juntar antes do corte para o suporte não perder os erros.
                if (File.Exists(path + ".1"))
                {
                    using var fsPrev = new FileStream(path + ".1", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var srPrev = new StreamReader(fsPrev);
                    tail = await srPrev.ReadToEndAsync() + tail;
                }
                // O ficheiro local está protegido em DPAPI; o upload de suporte
                // é explícito, por isso é aqui — e só aqui — que volta a texto.
                tail = OficinaDiag.Log.LogFile.DecodeText(tail);
            }
            // Mascara identificadores pessoais/do aparelho antes de sair para o
            // suporte: o registo local pode conter seriais, emails, telefones ou MACs.
            var sensitive = new List<string?>
            {
                _current?.Id?.TrimEnd('!'),
                _report?.Device.Serial,
                _report?.Results.TryGetValue("identity.imei", out var imei) == true ? imei.Value : null,
                _report?.Results.TryGetValue("identity.iccid", out var iccid) == true ? iccid.Value : null,
                _report?.Results.TryGetValue("device.wifi", out var wifi) == true ? wifi.Value : null,
                _report?.Results.TryGetValue("device.bluetooth", out var bt) == true ? bt.Value : null,
            };
            if (!string.IsNullOrEmpty(tail))
                tail = Security.Redactor.RedactText(tail, sensitive) ?? "";
            var safeContext = string.IsNullOrWhiteSpace(extraContext)
                ? null
                : Security.Redactor.RedactText(extraContext, sensitive);
            // A Cloud recusa logs vazios ou acima de 200k — corta para a
            // cauda (com marcador) ou devolve null quando não há nada.
            // O contexto do erro (a mensagem que o operador quis enviar) fica
            // na CABEÇA e o corte de 200k é feito já com ele descontado: se o
            // contexto entrasse antes do corte sem orçamento próprio, um registo
            // grande empurrava-o para fora da cauda (e o corte interno do
            // CloudClient, que guarda a cauda, voltaria a apagá-lo) — o suporte
            // recebia o log sem a razão do envio, a parte que interessa.
            var cabeca = string.IsNullOrWhiteSpace(safeContext)
                ? ""
                : safeContext + "\n\n—— registo da app ——\n";
            if (cabeca.Length > Cloud.IntakeRules.LogMaxChars)
                cabeca = cabeca[..Cloud.IntakeRules.LogMaxChars];
            var preparado = Cloud.IntakeRules.PrepareLogForUpload(
                tail, Cloud.IntakeRules.LogMaxChars - cabeca.Length);
            if (preparado is not null && cabeca.Length > 0)
                preparado = cabeca + preparado;
            if (preparado is null && cabeca.Length > 0)
                preparado = safeContext!.Length > Cloud.IntakeRules.LogMaxChars
                    ? safeContext[..Cloud.IntakeRules.LogMaxChars]
                    : safeContext;
            if (preparado is null) { Log(L10n.T("log.log.none")); return false; }
            var hint = _report is not null
                ? $"{_report.Platform} {_report.Device.Brand} {_report.Device.Model} {_report.Device.Os} {_report.Device.OsVersion}".Trim()
                : _current?.Label;
            var appVersion = _report?.ToolVersion
                ?? (System.Reflection.Assembly.GetEntryAssembly()
                    ?? System.Reflection.Assembly.GetExecutingAssembly()).GetName().Version?.ToString(3)
                ?? "0.0.0";
            var (ok, msg) = await _cloud.SendLogAsync(preparado, appVersion, hint);
            Log(ok ? $"{msg}" : L10n.F("log.log.fail", msg));
            return ok;
        }
        catch (Exception ex)
        {
            Log(L10n.F("log.log.fail", ex.Message));
            return false;
        }
    }

    private void Config_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private SettingsDialog? _settingsPanel;
    private System.Windows.IInputElement? _settingsPreviousFocus;

    internal void OpenSettings() => ShowSettings(null);
    private void OpenSettingsThen(Action afterClose) => ShowSettings(afterClose);
    private void ShowSettings(Action? afterClose)
    {
        if (_settingsPanel is not null) return;
        _settingsPreviousFocus = System.Windows.Input.Keyboard.FocusedElement;
        var dlg = new SettingsDialog(_config, _history);
        _settingsPanel = dlg;
        try { SettingsHost.Content = dlg.TakePanelContent(this); }
        catch
        {
            _settingsPanel = null;
            _settingsPreviousFocus = null;
            SettingsHost.Content = null;
            SettingsOverlay.Visibility = Visibility.Collapsed;
            dlg.ReleaseUnused();
            throw;
        }
        var ownerClosed = false;
        void OwnerClosed(object? sender, EventArgs e)
        {
            ownerClosed = true;
            dlg.CancelPanel();
        }
        Closed += OwnerClosed;
        dlg.PanelClosed += accepted =>
        {
            Closed -= OwnerClosed;
            SettingsHost.Content = null;
            SettingsOverlay.Visibility = Visibility.Collapsed;
            _settingsPanel = null;
            if (!ownerClosed && _settingsPreviousFocus is System.Windows.IInputElement focus)
                System.Windows.Input.Keyboard.Focus(focus);
            _settingsPreviousFocus = null;
            if (accepted) ApplySettings();
            if (!ownerClosed) afterClose?.Invoke();
        };
        SettingsOverlay.Visibility = Visibility.Visible;
        System.Windows.Input.KeyboardNavigation.SetTabNavigation(SettingsHost,
            System.Windows.Input.KeyboardNavigationMode.Cycle);
        System.Windows.Input.KeyboardNavigation.SetControlTabNavigation(SettingsHost,
            System.Windows.Input.KeyboardNavigationMode.Cycle);
        if (IsActive && System.Windows.Input.InputManager.Current.MostRecentInputDevice is System.Windows.Input.MouseDevice
            && System.Windows.SystemParameters.ClientAreaAnimation && !System.Windows.SystemParameters.HighContrast)
        {
            var transform = new System.Windows.Media.TranslateTransform(24, 0);
            SettingsHost.RenderTransform = transform;
            transform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
                new System.Windows.Media.Animation.DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase
                    { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                });
        }
        else SettingsHost.RenderTransform = System.Windows.Media.Transform.Identity;
        SettingsHost.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    private void SettingsBackdrop_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _settingsPanel?.CancelPanel();
        e.Handled = true;
    }

    private void ApplySettings()
    {
        _config.Save();
        // Retenção nova aplica-se já: o histórico relido esconde o que passou
        // do limite, sem esperar pelo próximo scan.
        _history.RetentionDays = _config.HistoryRetentionDays;
        AuditLog.Default.RetentionDays = _config.HistoryRetentionDays;
        AuditLog.Default.PruneNow();
        // «Nome de quem atende» entra no rodapé do Estado sem esperar por scan novo.
        UpdateRedesignReport();
        // O perfil também se muda nas Definições — e isto vale para TODOS os
        // caminhos que abrem o diálogo (cabeçalho, bancada, menu clássico):
        // sem esta aplicação comum, mudar para Balcão a partir das Definições
        // da bancada gravava a escolha mas o modo Técnico continuava ativo.
        var chosen = ProfileStore.Load(_config);
        if (chosen is not null && chosen != _profile)
        {
            ApplyProfile(chosen.Value);
            // Perfil simples não tem bancada — se ela estava aberta quando a
            // escolha mudou, a saída é para o redesenho, não ficar preso num
            // ecrã que o perfil novo não conhece.
            if (_profile != UserProfile.Tecnico && RedesignShell.Visibility != Visibility.Visible)
                ShowRedesign();
        }
        // o diálogo valida antes de guardar — aqui é sempre um URI parseable
        if (Cloud.DiagConfig.TryValidateCloudUrl(_config.CloudUrl, out var uri))
            _cloud.BaseUri = new Uri(uri.ToString().TrimEnd('/') + "/");
        Log($"cloud: {_config.CloudUrl}");
    }

    private async void Ai_Click(object sender, RoutedEventArgs e) =>
        await GenerateAiReportForPurposeAsync(null);

    private async void MaintenanceAi_Click(object sender, RoutedEventArgs e) =>
        await GenerateAiReportForPurposeAsync("maintenance");

    private bool _aiBusy;

    private void UpdateAiButtons()
    {
        var can = _report is not null && !_aiBusy && !_busy;
        AiButton.IsEnabled = can;
        MaintenanceAiButton.IsEnabled = can;
        AssistantScreen.SetAiEnabled(can);
    }

    private async Task GenerateAiReportForPurposeAsync(string? purpose)
    {
        if (_report is null || _aiBusy || _busy) return;
        var report = _report;
        var token = _config.GetShopToken();
        _aiBusy = true;
        AiButton.IsEnabled = false;
        MaintenanceAiButton.IsEnabled = false; // relatório IA é pago — sem double-submit
        AssistantScreen.SetAiEnabled(false);
        try
        {
            // Sem loja emparelhada vale a oferta de Natal, se ainda estiver
            // aberta. Pergunta-se antes do aviso de privacidade para ninguém
            // aceitar um envio que já não existe.
            var offer = false;
            if (token is null && ChristmasOffer.Announced)
            {
                switch (await _cloud.GetAiOfferStatusAsync())
                {
                    case Cloud.CloudClient.AiOfferStatus.Active:
                        offer = true;
                        break;
                    case Cloud.CloudClient.AiOfferStatus.Unreachable:
                        NotifyUser(L10n.T("cloud.offline"));
                        return;
                    default:
                        EndChristmasOffer();
                        if (!AppConfirmDialog.Confirm(this, L10n.T("dlg.ai.offer.ended"), L10n.T("dlg.ai.token.title")))
                            return;
                        break;
                }
            }
            // Aviso de privacidade: crash logs (~40KB com paths e usernames) vão
            // para o LLM via cloud — o técnico confirma antes de enviar.
            if (!AppConfirmDialog.Confirm(this, L10n.T("dlg.ai.privacy"),
                    L10n.T(offer ? "assistant.full.offer.title" : "dlg.ai.token.title")))
                return;
            string lang;
            if (token is not null || offer)
            {
                // O relatório sai no idioma da UI — forçar "pt" ignorava as
                // Opções e devolvia texto PT a quem trabalha em EN.
                lang = L10n.Current;
            }
            else
            {
                var tdlg = new TokenDialog { Owner = this };
                if (tdlg.ShowDialog() != true) return;
                token = tdlg.Token;
                lang = tdlg.Lang;
                // Só o código de emparelhamento (XXXX-YYYY da app da loja) — a
                // cloud troca-o por um token scoped "diag". Um token completo
                // colado é recusado: este PC nunca deve guardar poder total.
                if (!Cloud.IntakeRules.IsPairingCode(token))
                {
                    NotifyUser(L10n.T("log.pairing.codeonly"));
                    return;
                }
                Log(L10n.T("log.pairing"));
                var (pOk, pToken, pShop, pErr) = await _cloud.RedeemPairingAsync(token);
                if (!pOk) { NotifyUser(L10n.F("log.pairing.fail", pErr)); return; }
                NotifyUser(L10n.F("log.pairing.ok", pShop));
                token = pToken;
                if (tdlg.Remember)
                {
                    _config.SetShopToken(token, "diag");
                    _config.PairedShopName = pShop;
                    _config.Save();
                    UpdateHomeFooter();
                    // O emparelhamento acontece a meio do relatório de manutenção,
                    // depois do scan: a auditoria Pro só entra no próximo scan.
                    // O estado vem do relatório (não da seleção — o aparelho pode
                    // já ter sido desligado), iOS não tem auditoria de apps e uma
                    // checklist sem scan não tem «próximo scan» a repetir.
                    var scanned = report.Results.Keys.Any(k => !k.StartsWith("checklist.", StringComparison.Ordinal));
                    if (report.Platform == "android" && scanned)
                        NotifyUser(L10n.T("log.pairing.rescan"));
                }
            }
            NotifyUser(L10n.T("log.ai.gen"));
            AssistantScreen.AgentSaid(L10n.T("assistant.full.working"));
            var reply = offer
                ? await _cloud.GenerateOfferReportAsync(_config.GetOrCreateAiOfferInstallId(), report, lang, purpose)
                : await _cloud.RequestAiReportAsync(token, null, report, lang, purpose);
            // Uma loja cujo módulo acabou não fica pior do que quem não tem
            // conta: os mesmos dados, já autorizados, seguem pela oferta.
            if (reply.Code == "MODULE_NOT_ENTITLED" && ChristmasOffer.Announced
                && await _cloud.GetAiOfferStatusAsync() == Cloud.CloudClient.AiOfferStatus.Active)
                reply = await _cloud.GenerateOfferReportAsync(
                    _config.GetOrCreateAiOfferInstallId(), report, lang, purpose);
            if (reply.Code == "OFFER_ENDED") EndChristmasOffer();
            if (!reply.Ok)
            {
                // As recusas da oferta já são frases completas.
                NotifyUser(reply.Code?.StartsWith("OFFER_", StringComparison.Ordinal) == true
                    ? reply.Text : L10n.F("log.ai.fail", reply.Text));
                AssistantScreen.AgentSaid(reply.Code?.StartsWith("OFFER_", StringComparison.Ordinal) == true
                    ? reply.Text : L10n.T("assistant.full.failed"));
                return;
            }
            var text = reply.Text;
            // O relatório de manutenção é para o técnico/sala; não sobrescreve o
            // diagnóstico que viaja no envio ao cliente.
            if (purpose is null && ReferenceEquals(_report, report)) _lastAiReport = text;
            AssistantScreen.AgentSaid(L10n.T("assistant.full.ready"));
            // Guarda em HTML renderizado (entregável ao cliente) e abre no browser.
            var prefix = purpose == "maintenance" ? "ai-maint-report-" : "ai-report-";
            var dlg = new SaveFileDialog { Filter = L10n.T("dlg.ai.filter"), FileName = $"{prefix}{report.CollectedAt:yyyyMMdd-HHmm}.html" };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    File.WriteAllText(dlg.FileName, ReportBuilder.AiReportToHtml(report, text, ThemeManager.Current));
                }
                catch (Exception ex) { Log(L10n.F("log.err", ex.Message)); return; }
                NotifyUser(L10n.F("log.ai.saved", dlg.FileName));
                OpenHtmlFile(dlg.FileName);
            }
        }
        finally
        {
            _aiBusy = false;
            UpdateAiButtons();
        }
    }

    /// <summary>A oferta acabou: os botões voltam a dizer que a análise é Pro.</summary>
    private void EndChristmasOffer()
    {
        ChristmasOffer.Ended = true;
        ApplyStrings();
        AssistantScreen.RefreshTexts();
    }

    private Cloud.CloudOutbox? _outbox;

    /// <summary>
    /// Fila durável dos envios que falharam por rede. Criada à primeira
    /// utilização para não abrir pasta nenhuma em quem nunca envia à loja.
    /// </summary>
    private Cloud.CloudOutbox Fila => _outbox ??= new Cloud.CloudOutbox(
        Cloud.CloudOutbox.PastaPorDefeito,
        (code, corpo, chave, ct) => _cloud.SendIntakeForOutboxAsync(code, corpo, chave, ct));

    private async Task DrenarFilaAsync()
    {
        try
        {
            var destino = _cloud.BaseUri;
            var enviados = await Fila.DrenarAsync(
                (code, corpo, chave, ct) =>
                    _cloud.SendIntakeForOutboxAsync(code, corpo, chave, ct, destino),
                cloudDestino: destino.AbsoluteUri);
            if (enviados > 0) NotifyUser(L10n.F("log.outbox.enviados", enviados));
        }
        catch (Exception ex) { Log(L10n.F("log.err", ex.Message)); }
    }
}
