using System.Windows;
using System.Windows.Threading;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    private Cloud.UpdateChecker.UpdateInfo? _update;

    /// <summary>
    /// O updater PowerShell arranca no fim do download e fica à espera que
    /// este processo saia — «adiar» por causa de uma sessão de teste não o
    /// desarma. Sem esta guarda, um segundo clique descarregava outra vez e
    /// lançava um segundo updater: dois scripts a extrair sobre a mesma
    /// pasta de instalação em corrida.
    /// </summary>
    private bool _updateArmado;

    private enum UpdateStep { Available, Busy, Downloading, Ready, Failed }

    private UpdateStep _updateStep;
    private bool _updateLater;
    // Uma loja deixa o programa aberto dias seguidos: ver só ao abrir não chega.
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };

    /// <summary>
    /// Fechar agora estragava alguma coisa: uma leitura, um teste, o agente ou uma
    /// instalação. Cortar a escrita do sistema de um telemóvel pode deixá-lo sem arrancar.
    /// </summary>
    private bool WorkInProgress => _busy || _sendBusy || _aiBusy || _corujaFlowActive || _scanConsentOpen
        || HasInteractive || OwnedWindows.Count > 0 || _zoneChecklistOpen && ChecklistScreen.IsDirty;

    /// <summary>
    /// Os dois passos de uma atualização que uma prova de UI tem de substituir:
    /// descarregar a release a sério gasta 100 MB de rede, e o
    /// `Application.Current.Shutdown()` mata o processo do harness a meio. Foi
    /// por isso que o aviso de reinício nunca teve prova. Os valores por
    /// omissão são exactamente os de produção — o handler em si não mudou.
    /// </summary>
    internal Func<Cloud.UpdateChecker.UpdateInfo, Version, Task<(bool ok, string message)>> Baixar =
        BaixarDeProducao;

    internal Action Terminar = TerminarDeProducao;

    /// <summary>
    /// Os defeitos por omissão em métodos com nome. Um campo com um lambda era
    /// invisível: a prova substituía-o e mostrava que o aviso funciona, nunca
    /// que o caminho de produção é este. Com nome, a prova compara o
    /// `Method.Name` do delegate e chama o resto directamente.
    /// </summary>
    internal static string PastaDeInstalacao => AppContext.BaseDirectory;

    internal static Task<(bool ok, string message)> BaixarDeProducao(
        Cloud.UpdateChecker.UpdateInfo info, Version current) =>
        BaixarPara(PastaDeInstalacao, info, current);

    /// <summary>O mesmo com a pasta à escolha — é assim que a prova vê o argumento chegar.</summary>
    internal static Task<(bool ok, string message)> BaixarPara(
        string appDir, Cloud.UpdateChecker.UpdateInfo info, Version current) =>
        Cloud.UpdateChecker.DownloadAndStageAsync(info, appDir, current);

    internal static void TerminarDeProducao() => Application.Current.Shutdown();

    private void StartUpdateChecks()
    {
        HomeScreen.IsVisibleChanged += (_, _) => SyncUpdateNotice();
        // MSIX/Store não tem auto-update: nem vale a pena bater no GitHub.
        if (Cloud.UpdateChecker.IsPackagedApp()) return;
        _updateTimer.Tick += (_, _) => _ = CheckForUpdateAsync();
        _updateTimer.Start();
        _ = CheckForUpdateAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        // A versão comparada é a do assembly — nos builds dev é o <Version>
        // do csproj, que tem de ser >= o último tag (tools/version-check.mjs
        // falha o CI se ficar para trás). Não se podia usar o sufixo +sha do
        // InformationalVersion para detetar dev builds: as releases também
        // o trazem (v0.4.0 sai como "0.4.0+bbd9b6f…"), por isso essa via
        // congelava as actualizações de todas as instalações (#62).
        var current = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version
            ?? new Version(0, 0, 0);
        var info = await Cloud.UpdateChecker.CheckAsync(current);
        if (info is not null) ShowUpdate(info);
    }

    private void ShowUpdate(Cloud.UpdateChecker.UpdateInfo info)
    {
        // A versão que está a entrar é a que se anunciou: não se troca a meio.
        if (_updateArmado || _updateStep == UpdateStep.Downloading || _update?.Tag == info.Tag) return;
        // O que se disse da versão anterior não vale para esta. Uma falha contada no arranque fica.
        if (_update is not null) _updateStep = UpdateStep.Available;
        _update = info;
        _updateLater = false;
        UpdateButton.Visibility = Visibility.Visible;
        Log(L10n.F("log.update.avail", info.Tag));
        SyncUpdateNotice();
    }

    private void SetUpdateStep(UpdateStep step)
    {
        _updateStep = step;
        _updateLater = false;
        SyncUpdateNotice();
    }

    /// <summary>O convite só aparece no Início. O resto responde a quem carregou, esteja onde estiver.</summary>
    private void SyncUpdateNotice()
    {
        if (_update is null) return;
        UpdateButton.Content = L10n.F("btn.update", _update.Tag);
        UpdateButton.IsEnabled = _updateStep != UpdateStep.Downloading;
        UpdateNoticeText.Text = L10n.T(_updateStep switch
        {
            UpdateStep.Busy => "update.notice.busy",
            UpdateStep.Downloading => "update.notice.downloading",
            UpdateStep.Ready => "update.notice.ready",
            UpdateStep.Failed => "update.notice.failed",
            _ => "update.notice.available",
        });
        UpdateNowButton.Content = L10n.T(_updateArmado ? "update.restart" : "update.now");
        UpdateLaterButton.Content = L10n.T("update.later");
        UpdateNowButton.Visibility = UpdateLaterButton.Visibility =
            _updateStep == UpdateStep.Downloading ? Visibility.Collapsed : Visibility.Visible;
        UpdateNotice.Visibility = !_updateLater && (_updateStep != UpdateStep.Available || HomeScreen.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Esconde o aviso até à próxima abertura. Atualizar continua no menu.</summary>
    private void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        _updateLater = true;
        SyncUpdateNotice();
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update is null || _updateStep == UpdateStep.Downloading) return;
        // Aplicar a atualização encerra a app à força: o shutdown do updater
        // não respeita o cancelamento do OnClosing.
        if (WorkInProgress)
        {
            SetUpdateStep(UpdateStep.Busy);
            return;
        }
        try
        {
            if (!_updateArmado)
            {
                SetUpdateStep(UpdateStep.Downloading);
                Log(L10n.F("log.update.dl", _update.Tag));
                var current = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version
                    ?? new Version(0, 0, 0);
                var (ok, msg) = await Baixar(_update, current);
                Log(ok ? $"{msg}" : L10n.F("log.update.fail", msg));
                if (!ok)
                {
                    SetUpdateStep(UpdateStep.Failed);
                    return;
                }
                // Armado a partir daqui: o updater já corre em segundo plano e
                // aplica-se quando a app sair. Nunca pode haver um segundo download.
                _updateArmado = true;
            }
            SetUpdateStep(UpdateStep.Ready);
            // Durante a transferência pode ter começado um trabalho: a versão
            // descarregada não se perde e o aviso fica com «Reiniciar agora».
            if (WorkInProgress) return;
            // Antes a janela desaparecia sem explicação: a meio de uma sessão
            // de bancada parecia uma falha da app.
            MessageBox.Show(this, L10n.T("log.update.ready"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            // Com o aviso aberto, ligar um telemóvel ainda começa uma leitura.
            if (WorkInProgress) return;
            Terminar();
        }
        catch (Exception ex)
        {
            Log(L10n.F("log.err", ex.Message));
            SetUpdateStep(_updateArmado ? UpdateStep.Ready : UpdateStep.Failed);
        }
    }
}
