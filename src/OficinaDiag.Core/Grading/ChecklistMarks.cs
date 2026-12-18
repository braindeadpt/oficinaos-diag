using OficinaDiag.Devices;

namespace OficinaDiag.Grading;

/// <summary>
/// Marcas do checklist físico: 1 = ok · 2 = defeito · 3 = não visto ·
/// 4 = não se aplica · 0 = sem marca. Vive fora do diálogo para a regra poder
/// ser testada sem WPF — e para
/// nunca mais haver um indexer direto a rebentar em itens sem marca, que é o
/// caso normal de um relatório acabado de recolher.
/// </summary>
public static class ChecklistMarks
{
    /// <summary>
    /// Marca um item: premir o mesmo botão outra vez desmarca. Um item que
    /// ainda não tem marca vale 0 — ler com indexer aqui lançava
    /// `KeyNotFoundException` e a marca nunca pegava.
    /// </summary>
    public static int Toggle(IDictionary<string, int> marcas, string chave, int premida)
    {
        var atual = marcas.TryGetValue(chave, out var v) ? v : 0;
        var nova = atual == premida ? 0 : premida;
        marcas[chave] = nova;
        return nova;
    }

    public const int Good = 1;
    public const int Defect = 2;
    public const int NotSeen = 3;
    public const int NotApplicable = 4;

    /// <summary>Estado que a marca vira no relatório.</summary>
    public static string Status(int marca) => marca switch
    {
        Good => "pass",
        Defect => "fail",
        NotApplicable => "info",
        _ => "skipped",
    };

    /// <summary>Valor curto que a marca vira no relatório.</summary>
    public static string Value(int marca) => marca switch
    {
        Good => "ok",
        Defect => "defeito",
        NotApplicable => "não se aplica",
        _ => "não visto",
    };

    /// <summary>
    /// Passa as marcas por zonas para o relatório e devolve quantas escreveu.
    /// Uma zona desmarcada remove o check anterior — sem isto o utilizador
    /// não conseguia corrigir uma marca por engano. A nota do defeito viaja
    /// no detalhe para o mapa/detalhe técnico e fica também no dicionário
    /// estruturado para reabrir o checklist sem depender do idioma do rótulo.
    /// </summary>
    public static int ApplyZones(DeviceReport report, IReadOnlyDictionary<string, int> marcas,
        IReadOnlyDictionary<string, string> notas, Func<ZoneChecklistItem, string> rotulo)
    {
        var aplicadas = 0;
        foreach (var item in ZoneChecklist.Items)
        {
            var marca = marcas.TryGetValue(item.Key, out var v) ? v : 0;
            if (marca == 0)
            {
                report.Remove(item.Key);
                report.ChecklistNotes.Remove(item.Key);
                continue;
            }

            var nota = marca == Defect && notas.TryGetValue(item.Key, out var n)
                ? n.Trim() : "";
            if (nota.Length > 0) report.ChecklistNotes[item.Key] = nota;
            else report.ChecklistNotes.Remove(item.Key);

            var label = rotulo(item);
            var detail = nota.Length == 0 ? label : $"{label} — {nota}";
            report.Set(item.Key, Status(marca), Value(marca), detail);
            aplicadas++;
        }
        return aplicadas;
    }

    /// <summary>
    /// Passa as marcas para o relatório como checks `checklist.*` e devolve
    /// quantas escreveu. Itens sem marca ficam de fora — não é "não testado",
    /// é "o técnico não chegou a olhar".
    /// </summary>
    public static int Apply(DeviceReport report, IReadOnlyDictionary<string, int> marcas,
        Func<ChecklistItem, string> rotulo)
    {
        var aplicadas = 0;
        foreach (var item in Grader.ChecklistItems)
        {
            var marca = marcas.TryGetValue(item.Key, out var v) ? v : 0;
            if (marca == 0) continue;
            report.Set(item.Key, Status(marca), Value(marca), rotulo(item));
            aplicadas++;
        }
        return aplicadas;
    }
}
