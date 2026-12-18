using OficinaDiag.Zones;

namespace OficinaDiag.Grading;

/// <summary>
/// Linha do checklist por zonas do redesenho. As chaves são as mesmas dos
/// itens físicos já gravados em relatórios antigos — moldura/vidro/ecrã e
/// companhia não mudam de identidade só porque a UI passou a ser por zonas.
/// </summary>
public sealed record ZoneChecklistItem(
    string Key,
    DeviceZone Zone,
    string TitleKey,
    string HintKey,
    int Weight,
    bool ShowBack);

/// <summary>Catálogo das sete zonas visíveis do checklist físico DG-UX3.</summary>
public static class ZoneChecklist
{
    public static readonly ZoneChecklistItem[] Items =
    [
        new("checklist.screen_visual", DeviceZone.Screen,
            "chk.zone.screen", "chk.zone.screen.hint", 1, ShowBack: false),
        new("checklist.frame", DeviceZone.Frame,
            "chk.zone.frame", "chk.zone.frame.hint", 1, ShowBack: true),
        new("checklist.backglass", DeviceZone.Back,
            "chk.zone.backglass", "chk.zone.backglass.hint", 1, ShowBack: true),
        new("checklist.cameras", DeviceZone.Cameras,
            "chk.zone.cameras", "chk.zone.cameras.hint", 1, ShowBack: true),
        new("checklist.buttons", DeviceZone.Buttons,
            "chk.zone.buttons", "chk.zone.buttons.hint", 1, ShowBack: false),
        new("checklist.charge_port", DeviceZone.Port,
            "chk.zone.port", "chk.zone.port.hint", 1, ShowBack: false),
        new("checklist.sim_tray", DeviceZone.Sim,
            "chk.zone.sim", "chk.zone.sim.hint", 0, ShowBack: false),
    ];

    /// <summary>
    /// Estado guardado no relatório: 0 sem marca · 1 bom · 2 defeito ·
    /// 3 não visto · 4 não se aplica. «Não se aplica» é uma avaliação
    /// consciente (ex.: telemóvel eSIM sem gaveta); «não visto» não é.
    /// </summary>
    public static int StateFrom(Devices.CheckResult check) => check.Status switch
    {
        "pass" => 1,
        "warn" or "fail" => 2,
        "info" => 4,
        _ => 3,
    };

    /// <summary>Zonas avaliadas — bom/defeito/não se aplica contam; não visto não.</summary>
    public static int EvaluatedCount(IReadOnlyDictionary<string, int> marks) =>
        Items.Count(item => marks.TryGetValue(item.Key, out var state)
            && state is 1 or 2 or 4);
}
