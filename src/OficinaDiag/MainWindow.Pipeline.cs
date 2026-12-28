using System.Windows;
using OficinaDiag.Devices;

namespace OficinaDiag;

/// <summary>
/// Modo do aparelho na bancada técnica e anfitrião de sessões interativas
/// (SCAN+ / Perfil) integrados diretamente no shell do redesenho.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>
    /// Reflete o modo do aparelho nas secções da bancada técnica. Sem aparelho
    /// (ou modo desconhecido) a bancada fica limpa; nos modos de firmware
    /// (BROM/EDL/Odin/DFU/Fastboot/Recovery) destaca o aviso dedicado.
    /// </summary>
    private void SyncStageVisibility()
    {
        var mode = _current?.Mode ?? DeviceMode.Unknown;
        var diag = PipelineStages.AllowsDiagnosticar(mode);
        var firmwareOnly = !diag;
        RepararFirmwareHint.Visibility = firmwareOnly ? Visibility.Visible : Visibility.Collapsed;
        SyncToolReasons();
    }

    /// <summary>O que falta para usar cada ferramenta. Só se vê com o botão dela desligado.</summary>
    private void SyncToolReasons()
    {
        var phone = _busy ? "tools.why.busy" : _current is null ? "tools.why.phone"
            : _current.State == "unauthorized" ? "tools.why.ready"
            : _current.State != "ready" ? "tools.why.system" : null;
        foreach (var row in new[] { BenchRow, PerfRow, TestRow, AppsRow })
            row.Reason = L10n.T(phone ?? "tools.why.busy");
        MaintenanceRow.Reason = DeepRow.Reason = L10n.T(phone ?? "tools.why.android");
        MirrorRow.Reason = L10n.T(_mirrorRunning ? "tools.why.mirror" : phone ?? "tools.why.android");
        CompareRow.Reason = L10n.T(_busy ? "tools.why.busy" : "tools.why.report");
        // Uma leitura guardada também serve para perguntar, mesmo sem o telemóvel ligado.
        var canAsk = _report is not null || _current is { State: "ready" };
        WorkbenchQuestion.IsEnabled = WorkbenchAskButton.IsEnabled = WorkbenchExamples.IsEnabled = canAsk;
        WorkbenchAskText.Text = L10n.T(canAsk ? "workbench.ask.text" : phone ?? "tools.why.phone");
        ChecklistRow.Reason = ServiceRow.Reason = LogRow.Reason = L10n.T("tools.why.busy");
    }

    // ── painel interativo embutido (Bench/Perf) ─────────────────────

    /// <summary>
    /// Sessão interativa a decorrer dentro do Workspace do redesenho — cobre a
    /// vista ativa até o técnico voltar. Uma de cada vez: fechar uma sessão a
    /// meio deita fora as medições, por isso o painel manda enquanto vive.
    /// </summary>
    private UIElement? _interactive;

    internal void OpenInteractive(UIElement panel)
    {
        // Uma sessão de cada vez: abrir outra por cima substituía o painel
        // sem confirmação — a primeira continuava em segundo plano e as
        // medições já não tinham onde ser gravadas.
        if (_interactive is not null)
        {
            Log(L10n.T("log.interactive.busy"));
            return;
        }
        StopTelemetry();
        _interactive = panel;
        InteractiveContent.Content = panel;
        InteractiveHost.Visibility = Visibility.Visible;
        RedesignNav.IsEnabled = false;
    }

    /// <summary>Há uma sessão interativa aberta (mesmo antes de começar a medir).</summary>
    internal bool HasInteractive => _interactive is not null;

    internal void CloseInteractive()
    {
        InteractiveContent.Content = null;
        InteractiveHost.Visibility = Visibility.Collapsed;
        _interactive = null;
        RedesignNav.IsEnabled = !_busy;
        // Durante o encerramento da app não há página para retomar.
        if (_busy) return;
        // O painel cobria a página sem a substituir. Revalidar o USB (pode
        // ter mudado durante a medição) e manter a secção e a posição.
        SelectDevice(_current, announce: false);
        LayoutAssistant();
    }

    private void InteractiveBack_Click(object sender, RoutedEventArgs e)
    {
        if (_interactive is IInteractiveSession session) session.RequestClose();
    }
}
