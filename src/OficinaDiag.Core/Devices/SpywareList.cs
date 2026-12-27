using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>Spyware: feita para vigiar às escondidas. Control: localização, controlo parental, antirroubo ou acesso remoto, que pode ser legítima.</summary>
public enum WatchAppKind { Spyware, Control }

/// <summary>Uma app instalada que está na lista, com a família que a identifica.</summary>
public sealed record WatchApp(string Package, string Family, WatchAppKind Kind);

/// <summary>
/// Compara as apps instaladas com a lista pública de apps espiãs. A lista vem de
/// tools/gen-spyware-list.py e vai embutida: funciona sem internet.
/// Só o nome exato conta. Não estar na lista não prova que o telemóvel está limpo.
/// </summary>
internal static class SpywareList
{
    private static readonly Lazy<Dictionary<string, WatchApp>> Known = new(Load);

    private static Dictionary<string, WatchApp> Load()
    {
        // Sem a lista nada se podia concluir: falha, em vez de dizer que nada foi encontrado.
        using var stream = typeof(SpywareList).Assembly.GetManifestResourceStream("spyware-android.tsv")
            ?? throw new InvalidOperationException("spyware-android.tsv em falta no programa");
        using var reader = new StreamReader(stream);
        var known = new Dictionary<string, WatchApp>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            known[parts[0]] = new WatchApp(parts[0], parts[2],
                parts[1] == "control" ? WatchAppKind.Control : WatchAppKind.Spyware);
        }
        return known;
    }

    /// <summary>
    /// `pm list packages`, com as apps de sistema: muitas destas imitam-lhes o nome.
    /// <c>null</c> quando o telemóvel não respondeu com uma lista, para nunca se
    /// confundir «não foi possível verificar» com «nada encontrado».
    /// </summary>
    internal static IReadOnlyList<WatchApp>? Find(string? pmOutput)
    {
        var installed = AndroidSecurityAudit.ParseUserPackages(pmOutput);
        // O pacote «android» existe sempre: sem ele a lista veio vazia ou cortada.
        if (installed is null || installed.All(a => a.Package != "android")) return null;
        return installed.Select(a => Known.Value.GetValueOrDefault(a.Package))
            .OfType<WatchApp>().Distinct()
            .OrderBy(a => a.Kind).ThenBy(a => a.Package, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Os avisos da auditoria seguem para relatórios e para a Cloud. O número de apps
    /// fica certo, mas o nome de uma app de vigilância não pode ir com eles.
    /// </summary>
    internal static void HideNames(DeviceReport r)
    {
        if (r.WatchApps is not { Count: > 0 } apps) return;
        // O serviço de acessibilidade traz o pacote repetido: sai a palavra toda.
        var names = new Regex(@"(?<![\w.])(" + string.Join('|', apps.Select(a => Regex.Escape(a.Package))) + @")(?![\w.])(/[^\s,]+)?");
        foreach (var (key, check) in r.SnapshotResults())
            if (key.StartsWith("security.audit.", StringComparison.Ordinal) && check.Detail is { } detail && names.IsMatch(detail))
                r.Set(key, check.Status, check.Value, names.Replace(detail, "app por identificar"));
    }
}
