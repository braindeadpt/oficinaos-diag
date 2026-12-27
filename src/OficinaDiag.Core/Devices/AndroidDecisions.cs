using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>
/// Decisões do <c>AndroidCollector</c> sobre o que escrever no relatório,
/// separadas do adb para serem testadas sem dispositivo. O coletor só aplica
/// o resultado em <c>r.Set(reading.Status, reading.Value, reading.Note)</c> —
/// nenhuma regra de estado fica lá.
/// </summary>
internal static class AndroidDecisions
{
    /// <summary>Uma linha do relatório: estado, valor e nota opcional.</summary>
    internal readonly record struct Reading(string Status, string Value, string? Note);

    /// <summary>
    /// Bootloader a partir de <c>ro.boot.verifiedbootstate</c>. A prop ausente
    /// é `skipped`, não `warn`: não se sabe, logo não se penaliza.
    /// </summary>
    internal static Reading Bootloader(string? verifiedBootState) => verifiedBootState is null
        ? new Reading("skipped", "prop ausente",
            "ro.boot.verifiedbootstate não exposto neste Android — não verificável")
        : new Reading(verifiedBootState == "green" ? "pass" : "warn", verifiedBootState,
            "estado de verificação do arranque reportado pelo aparelho");

    /// <summary>
    /// Contas de fabricante/Google para a revenda. `null` do parser = sem
    /// prova em nenhum dos sentidos (Samsung mostra só histórico): é
    /// `skipped` — nunca `warn`, que capava a nota em C com «conta(s)
    /// ativas» inventadas, nem `pass`, que tranquilizava às cegas.
    /// </summary>
    internal static Reading SecurityAccounts(int? count) => count switch
    {
        null => new Reading("skipped", "não verificável neste modelo",
            "confirma em Definições, Contas. Repor o telemóvel com uma conta ativa pode bloqueá-lo"),
        0 => new Reading("pass", "sem contas", "sem contas — FRP não dispara num reset"),
        { } n => new Reading("warn", $"{n} conta(s)",
            "conta(s) do fabricante/Google ativas — um reset dispara FRP; desvincular antes de vender"),
    };

    /// <summary>
    /// SIM a partir de <c>gsm.sim.state</c>, um estado por ranhura. Só
    /// NETWORK_LOCKED e CARD_RESTRICTED prendem o telemóvel a uma operadora.
    /// PERM_DISABLED é o cartão inutilizado por códigos PUK errados: troca-se
    /// o cartão e o telemóvel fica bom.
    /// </summary>
    internal static Reading? Sim(string? state, string? carrier)
    {
        const StringSplitOptions clean = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var slots = (state ?? "").Split(',', clean);
        if (state is null || slots.Length == 0) return null;
        var carriers = string.Join(", ", (carrier ?? "").Split(',', clean).Distinct());
        (string Status, string? Note) verdict =
            slots.Any(s => s is "NETWORK_LOCKED" or "CARD_RESTRICTED")
                ? ("fail", "lock de operadora — não aceita SIM de outras redes")
            : slots.Contains("PERM_DISABLED")
                ? ("warn", "cartão SIM bloqueado de vez, precisa de ser trocado — não é defeito do telefone")
            : slots.Any(s => s is "PIN_REQUIRED" or "PUK_REQUIRED")
                ? ("warn", "cartão pede PIN/PUK — não é defeito do telefone")
            : ("info", null);
        return new Reading(verdict.Status, state, string.Join(" — ", new[]
        {
            verdict.Note, carriers.Length == 0 ? null : $"operadora: {carriers}",
        }.Where(n => n is not null)));
    }

    /// <summary>Valor de security.mdm quando quem manda no telemóvel é a Coruja.</summary>
    internal const string CorujaOwner = "proteção da Coruja";

    internal const string ManagedProfile = "perfil gerido, por confirmar";

    /// <summary>
    /// MDM a partir do `dumpsys device_policy`. `security.mdm` está nos
    /// HardLocks do Grader: qualquer falso positivo capa o grau em D.
    /// </summary>
    /// <remarks>
    /// Um perfil de trabalho ou de supervisão parental não prova que o
    /// aparelho é de uma empresa, mas também não deixa dizer «sem gestão».
    /// </remarks>
    internal static Reading Mdm(bool? hasDeviceOwner, bool hasProfileOwner = false, string? owner = null) => hasDeviceOwner switch
    {
        // Fomos nós que a pusemos, a pedido: não é uma empresa a mandar no aparelho.
        true when owner == Install.CorujaInstallPrechecks.CorujaPackage => new Reading("pass", CorujaOwner,
            "a Coruja protege este telemóvel; antes de o vender, tira a proteção no ecrã Família"),
        not true when hasProfileOwner => new Reading("skipped", ManagedProfile,
            "há um perfil de trabalho ou de supervisão, confirma nas Definições se é do dono e se pode ser retirado"),
        true => new Reading("warn", "gestão remota ativa",
            "device/profile owner definido — pode estar bloqueado a empresa ou contrato de leasing"),
        false => new Reading("pass", "sem gestão remota", null),
        null => new Reading("skipped", "não lido",
            "a gestão remota não foi lida neste aparelho, confirma nas Definições antes de comprar ou vender"),
    };

    /// <summary>
    /// Tensão da célula em mV. As células atuais carregam até perto de 4,5 V:
    /// o limite antigo de 4,4 V dava aviso a baterias boas com a carga cheia.
    /// </summary>
    internal static Reading BatteryVoltage(double millivolts) => new(
        millivolts is < 3400 or > 4600 ? "warn" : "info",
        $"{millivolts / 1000:0.00} V",
        millivolts is < 3400 or > 4600 ? "fora da faixa normal, 3.4 a 4.6 V" : null);

    /// <summary>
    /// Bateria ausente (`present: false`, bancada/emulador): nada de nível,
    /// temperatura ou tensão é medível. `null` = há bateria, seguir a recolha.
    /// </summary>
    internal static Reading? BatteryPresence(bool? present) => present == false
        ? new Reading("unavailable", "sem bateria exposta",
            "dumpsys battery reporta present=false — nível, temperatura e tensão não são medíveis aqui")
        : null;

    /// <summary>
    /// Capacidade por `mSavedBatteryAsoc` quando o kernel não expõe
    /// `charge_full` (Samsung OneUI): o fuel gauge dá a saúde em percentagem.
    /// `null` = sem leitura válida, não se escreve capacidade.
    /// </summary>
    internal static Reading? CapacityFromSavedAsoc(int? asoc) => asoc is { } a
        ? new Reading(a >= 80 ? "pass" : a >= 60 ? "warn" : "fail", $"{a}%",
            "saúde calculada pelo fuel gauge OneUI (mSavedBatteryAsoc) — kernel sem charge_full")
        : null;

    /// <summary>
    /// Saída de <c>ProbeStorageWear</c>. O desgaste vem em classes de 10 %, de 1 a 11, e a
    /// reserva em 1 (normal), 2 (80 % gasta) ou 3 (no fim). O zero é «não definido».
    /// </summary>
    internal static Reading StorageWear(string? probe)
    {
        var lines = (probe ?? "").Split('\n').Select(l => l.Trim()).ToList();
        int? Worst(string kind, int max) => lines.Where(l => l.StartsWith(kind, StringComparison.Ordinal))
            .SelectMany(l => Regex.Matches(l, @"0x([0-9A-Fa-f]{1,2})\b"))
            .Select(m => Convert.ToInt32(m.Groups[1].Value, 16))
            .Where(v => v >= 1 && v <= max).Select(v => (int?)v).Max();

        var life = Worst("life:", 11);
        var reserve = Worst("eol:", 3);
        var spent = life is { } c ? $"classe {c}/11 (~{Math.Min(100, c * 10)}% de vida gasta)" : null;
        if (reserve >= 2)
            return new Reading("warn", "perto do fim" + (spent is null ? "" : ", " + spent), reserve == 3
                ? "a reserva da memória está no fim: copiar os dados já"
                : "a memória já gastou cerca de 80% da reserva: copiar os dados e prever a troca");
        if (spent is not null)
            return new Reading(life >= 9 ? "warn" : "info", spent, "desgaste estimado reportado pela própria memória");
        if (reserve == 1)
            return new Reading("info", "reserva normal", "a memória não mostra a percentagem, só diz que a reserva está normal");
        return lines.Contains("denied")
            ? new Reading("unavailable", "requer root", "a memória expõe o desgaste mas o shell não o lê")
            : new Reading("unavailable", "não disponível neste aparelho", "a maioria dos telemóveis não mostra o desgaste ao computador");
    }

    /// <summary>
    /// <c>dumpsys thermalservice</c>: 0 é sem travagem, 1 e 2 calor ligeiro e moderado, 3 ou mais
    /// é travagem forte. Sem o sensor pronto o Android também escreve 0, e isso não quer dizer nada.
    /// </summary>
    internal static Reading HeatAlert(string? dump)
    {
        var level = Regex.Match(dump ?? "", @"^\s*Thermal Status:\s*(\d+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var ready = Regex.IsMatch(dump ?? "", @"HAL Ready:\s*true", RegexOptions.IgnoreCase);
        // Um nível acima de zero só pode ter vindo de uma leitura.
        if (!level.Success || !int.TryParse(level.Groups[1].Value, out var n) || n > 6 || n == 0 && !ready)
            return new Reading("unavailable", "não disponível neste aparelho", "o Android não diz se está a travar por causa do calor");
        return n switch
        {
            0 => new Reading("info", "sem aviso", null),
            1 or 2 => new Reading("info", "calor moderado", "normal a carregar ou depois de uso intenso"),
            _ => new Reading("warn", "calor excessivo", "o Android está a travar o telemóvel para o arrefecer: deixar arrefecer e repetir"),
        };
    }
}
