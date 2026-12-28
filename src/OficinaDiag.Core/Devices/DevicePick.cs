namespace OficinaDiag.Devices;

/// <summary>
/// Decisão de bancada quando um aparelho novo aparece e já lá está um.
/// A regra histórica («o primeiro fica, um segundo nunca rouba») protegia o
/// trabalho em curso mas tinha um buraco: o adb inventa entradas fantasma —
/// qualquer processo a escutar numa porta de emulador (5554–5585) aparece
/// como `emulator-NNNN offline` — e se o fantasma chegasse primeiro, o
/// telemóvel real ligado a seguir nunca tomava a bancada: o operador ficava
/// a olhar para um «Android (offline)» que não era o aparelho dele, com o
/// scan automático morto porque o fantasma nunca chega a `ready`.
///
/// A regra: roubar a uma bancada MORTA não é roubar. Um candidato utilizável
/// (`ready`) toma sempre o lugar de um titular que não pode correr nada
/// (offline/unauthorized/recovery/…); entre dois `ready` continua a valer
/// quem lá está — o segundo telemóvel não interrompe o primeiro.
/// </summary>
public static class DevicePick
{
    /// <summary>
    /// true = o candidato deve ficar com a bancada. Bancada vazia aceita
    /// qualquer estado — um aparelho por autorizar continua a ser mostrado
    /// para a UI poder instruir o operador. Com titular, só um candidato
    /// `ready` toma o lugar, e só de um titular não-`ready`.
    /// </summary>
    /// <param name="held">
    /// O telemóvel em que o assistente está a trabalhar. Desaparece da lista enquanto reinicia ou recebe o
    /// sistema: nessa altura nenhum outro lhe fica com o lugar (visto com um iPhone ligado ao lado).
    /// </param>
    public static bool ShouldTakeBench(DetectedDevice? current, DetectedDevice candidate, string? held = null)
    {
        // No modo de instalação o número é outro, por isso esse não se compara.
        if (held is not null && !DeviceIds.Same(held, candidate.Id) && candidate.Mode != DeviceMode.SamsungOdin) return false;
        return current is null || (candidate.State == "ready" && current.State != "ready");
    }
}
