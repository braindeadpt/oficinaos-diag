using System.Globalization;
using System.Windows;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Maintenance;
using OficinaDiag.Recipes;

namespace OficinaDiag;

public partial class MainWindow : Window
{
    /// <summary>
    /// Limpeza/otimização Android medida — desde a DG-2b é a primeira receita
    /// grátis do motor: o mesmo trabalho do AndroidMaintenance, agora declarativo,
    /// auditado no journal e com desfazer/retoma. Grava o antes/depois no
    /// relatório (fora de Results: não é um check de diagnóstico, não entra
    /// no grau nem nas vistas automáticas).
    /// </summary>
    private void Maintenance_Click(object sender, RoutedEventArgs e) =>
        _ = OpenMaintenance();

    /// <summary>
    /// Corpo da limpeza — chamado pelo botão LIMPEZA e pelo template de
    /// serviço "otimização" (ServiceDialog), que não tem checklist próprio:
    /// a limpeza medida já é o serviço. Devolve true quando a limpeza foi
    /// gravada — quem entrou pelo SERVIÇO usa-o para fechar o serviço.
    /// </summary>
    private bool OpenMaintenance(IReadOnlyDictionary<string, object?>? actionPreset = null)
    {
        if (_current is null || _current.Kind != DeviceKind.Android || _current.State != "ready")
        {
            Log(L10n.T("log.maint.nodev"));
            return false;
        }
        // Limpeza sem scan é válida — o relatório mínimo é o mesmo do checklist.
        if (_report is null)
        {
            _report = new DeviceReport
            {
                Platform = "android",
                Device = { Serial = _current.Id.TrimEnd('!') },
            };
            _reportDeviceId = _current.Id;
        }
        else if (!DeviceIds.Same(_reportDeviceId, _current.Id))
        {
            // O relatório aberto é de OUTRO aparelho — gravar a limpeza dele
            // aqui misturava medições de dois telemóveis no mesmo documento.
            Log(L10n.T("log.test.mismatch"));
            return false;
        }

        // _busy pausa o ticker de telemetria durante o diálogo inteiro: as
        // leituras do coletor não podem colidir com os comandos da limpeza.
        _busy = true;
        try
        {
            var serial = _current.Id.TrimEnd('!');
            var exec = new DeviceExec(_adbPath);
            var journal = new RecipeRunJournal();
            var recipe = EmbeddedRecipes.LoadMaintenance();

            // Os valores de reposição das animações vêm da limpeza mais antiga
            // conhecida — escondidos, como o caminho antigo os usava. Um valor
            // nulo no aparelho escreve-se como «null» (o settings put apaga).
            var preset = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (_report.Maintenance?.AnimationsBefore is { } anim)
            {
                preset["restore_window"] = ScaleText(anim.Window);
                preset["restore_transition"] = ScaleText(anim.Transition);
                preset["restore_animator"] = ScaleText(anim.Animator);
            }
            if (actionPreset is not null)
                foreach (var kv in actionPreset)
                    preset[kv.Key] = kv.Value;

            var engine = new RecipeEngine(exec, journal: journal);
            var window = new RecipeRunWindow(recipe, engine, journal, new RecipeRunRequest
            {
                TargetSerial = serial,
                Model = _current.Label,
                Platform = RecipePlatform.Android,
            }, preset, () => new DeviceExec(_adbPath), _report.Maintenance,
                profile: _profile) { Owner = this };
            window.ShowDialog();

            var result = window.Result;
            if (result is null || window.WasReverted
                || !MaintenanceRecipeReport.HasActions(result.Steps))
                return false;

            // O relatório antes/depois reconstrói-se das capturas do journal —
            // as mesmas medições que o caminho antigo gravava.
            _report.Maintenance = MaintenanceRecipeReport.Build(
                recipe, journal, result.RunId, result.Steps, _report.Maintenance);
            Log(L10n.T("maint.saved"));
            // A limpeza não mexe em Results nem no grau — mas o relatório ficou
            // mais completo, por isso os botões de exportação acordam como no scan.
            // SyncReportButtons chama UpdateAiButtons: acende também a IA
            // MANUT. — sem isto a entrada via SERVIÇO→Otimização só tinha a
            // IA genérica e perdia o relatório de manutenção dedicado.
            SyncReportButtons();
            return true;
        }
        finally { _busy = false; }
    }

    /// <summary>Escala de animação como o adb a escreve — nula é o apagar («null»).</summary>
    private static string ScaleText(double? scale) =>
        scale?.ToString("0.##", CultureInfo.InvariantCulture) ?? "null";
}
