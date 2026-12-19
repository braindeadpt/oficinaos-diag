using OficinaDiag.Devices;

namespace OficinaDiag.Install;

public enum TvBoxVerdict { Unknown, Box, NotBox }

/// <summary>
/// Deteção de box Android TV a partir do que o scan já recolhe — os coletores
/// não se tocam. Boxes não têm bateria nem modem: «sem bateria exposta» é o
/// sinal forte; bateria funcional descarta. Sem scan ou sem sinal, fica
/// indeterminado e o cartão diz-o honestamente em vez de adivinhar.
/// </summary>
public static class TvBoxDetection
{
    /// <summary>applicationId do launcher TV Bela — a instalação/configuração é fase própria.</summary>
    public const string LauncherPackage = "pt.oficinaos.tvlauncher";

    // Receita adb obrigatória para a fase de instalação/configuração (dono,
    // DG-UX4): primeiro «am force-stop pt.oficinaos.tvlauncher» e só depois
    // «am start … --ez skip true» — o launcher ignora os extras de teste se
    // já estiver a correr. Não implementado nesta fase; fica registado aqui
    // para quem pegar na instalação não inverter a ordem.
    //
    // DG-6 — deteção mais certa (registado na revisão do DG-UX4, não fazer
    // aqui): usar o sinal próprio de Android TV — «pm has-feature
    // android.software.leanback» ou ro.build.characteristics com «tv» — em
    // vez de só a bateria. Há boxes que dizem ter bateria a 100% e hoje
    // saem como «não é box».
    public static TvBoxVerdict Evaluate(DeviceReport? report)
    {
        if (report is null) return TvBoxVerdict.Unknown;
        if (!report.Platform.Equals("android", StringComparison.OrdinalIgnoreCase))
            return TvBoxVerdict.NotBox;

        // Bateria medida (nível, capacidade ou saúde com valor) — telemóvel
        // ou tablet, não é box.
        foreach (var key in new[] { "battery.level", "battery.capacity", "battery.health" })
        {
            if (report.Results.TryGetValue(key, out var check)
                && !string.IsNullOrWhiteSpace(check.Value)
                && check.Status is not ("skipped" or "unavailable"))
                return TvBoxVerdict.NotBox;
        }

        // «present: false» no dumpsys — sem bateria exposta é o sinal forte
        // de box/stick ligado à corrente.
        if (report.Results.TryGetValue("battery.present", out var presence)
            && presence.Value?.Contains("sem bateria", StringComparison.OrdinalIgnoreCase) == true)
            return TvBoxVerdict.Box;

        return TvBoxVerdict.Unknown;
    }
}
