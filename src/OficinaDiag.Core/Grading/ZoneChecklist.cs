using OficinaDiag.Zones;

namespace OficinaDiag.Grading;

/// <summary>
/// Linha do checklist físico do redesenho. As chaves são as mesmas dos
/// itens físicos já gravados em relatórios antigos — moldura/vidro/ecrã,
/// sinais de líquido, biometria e áudio não mudam de identidade só porque
/// a UI passou a ser por zonas.
/// </summary>
public sealed record ZoneChecklistItem(
    string Key,
    DeviceZone Zone,
    string TitleKey,
    string HintKey,
    int Weight,
    bool ShowBack)
{
    /// <summary>Indica se o item avalia uma zona exterior que entra no grau de aspeto.</summary>
    public bool IsExterior => Zone != DeviceZone.Interior;
}

/// <summary>
/// Catálogo completo dos doze itens do checklist físico no redesenho:
/// sete zonas exteriores (aspeto) e cinco verificações interiores/funcionais
/// (líquido, biometria e áudio), em paridade 1:1 com <see cref="Grader.ChecklistItems"/>.
/// </summary>
public static class ZoneChecklist
{
    /// <summary>Sete zonas exteriores visíveis — alimentam o grau de aspeto.</summary>
    public static readonly ZoneChecklistItem[] ExteriorItems =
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
    /// Cinco verificações interiores/funcionais — não entram no aspeto exterior,
    /// mas pesam diretamente no <see cref="Grader"/> (líquido impõe teto D imediato).
    /// </summary>
    public static readonly ZoneChecklistItem[] InteriorItems =
    [
        new("checklist.liquid", DeviceZone.Interior,
            "chk.zone.liquid", "chk.zone.liquid.hint", 2, ShowBack: false),
        new("checklist.biometrics", DeviceZone.Interior,
            "chk.zone.biometrics", "chk.zone.biometrics.hint", 1, ShowBack: false),
        new("checklist.speaker", DeviceZone.Interior,
            "chk.zone.speaker", "chk.zone.speaker.hint", 1, ShowBack: false),
        new("checklist.earpiece", DeviceZone.Interior,
            "chk.zone.earpiece", "chk.zone.earpiece.hint", 1, ShowBack: false),
        new("checklist.mic", DeviceZone.Interior,
            "chk.zone.mic", "chk.zone.mic.hint", 1, ShowBack: false),
    ];

    /// <summary>Todos os doze itens do checklist físico (exteriores seguidos de interiores/funcionais).</summary>
    public static readonly ZoneChecklistItem[] Items = [.. ExteriorItems, .. InteriorItems];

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

    /// <summary>Itens avaliados (exteriores e funcionais) — bom/defeito/não se aplica contam; não visto não.</summary>
    public static int EvaluatedCount(IReadOnlyDictionary<string, int> marks) =>
        Items.Count(item => marks.TryGetValue(item.Key, out var state)
            && state is 1 or 2 or 4);

    /// <summary>Zonas exteriores avaliadas — base do progresso do grau de aspeto exterior.</summary>
    public static int EvaluatedExteriorCount(IReadOnlyDictionary<string, int> marks) =>
        ExteriorItems.Count(item => marks.TryGetValue(item.Key, out var state)
            && state is 1 or 2 or 4);
}
