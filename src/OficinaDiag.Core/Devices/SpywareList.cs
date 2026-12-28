using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>Spyware: feita para vigiar às escondidas. Control: localização, controlo parental, antirroubo ou acesso remoto, que pode ser legítima.</summary>
public enum WatchAppKind { Spyware, Control }

/// <summary>Uma app instalada que está na lista, com a família que a identifica.</summary>
/// <param name="BySigner">O nome não está na lista: foi a assinatura que a denunciou.</param>
public sealed record WatchApp(string Package, string Family, WatchAppKind Kind, bool BySigner = false);

/// <summary>
/// Compara as apps instaladas com a lista pública de apps espiãs. A lista vem de
/// tools/gen-spyware-list.py e vai embutida: funciona sem internet.
/// Conta o nome exato ou o certificado que assina a app. Não estar na lista não prova que o telemóvel está limpo.
/// </summary>
internal static class SpywareList
{
    private static readonly Lazy<Dictionary<string, WatchApp>> Known = new(() => Load("spyware-android.tsv"));

    /// <summary>SHA-1 do certificado → família. Quem muda o nome à app continua a assiná-la com a mesma chave.</summary>
    private static readonly Lazy<Dictionary<string, WatchApp>> KnownSigners = new(() => Load("spyware-certs.tsv"));

    private static Dictionary<string, WatchApp> Load(string file)
    {
        // Sem a lista nada se podia concluir: falha, em vez de dizer que nada foi encontrado.
        using var stream = typeof(SpywareList).Assembly.GetManifestResourceStream(file)
            ?? throw new InvalidOperationException($"{file} em falta no programa");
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
        return Sorted(installed.Select(a => Known.Value.GetValueOrDefault(a.Package)).OfType<WatchApp>().Distinct());
    }

    private static List<WatchApp> Sorted(IEnumerable<WatchApp> apps) =>
        apps.OrderBy(a => a.Kind).ThenBy(a => a.Package, StringComparer.Ordinal).ToList();

    /// <summary>Junta às apps encontradas pelo nome as que têm outro nome mas a mesma assinatura.</summary>
    internal static IReadOnlyList<WatchApp> AddBySigner(IReadOnlyList<WatchApp> byName, IEnumerable<InstalledSigner> signers) =>
        Sorted(byName.Concat(signers.Where(s => byName.All(a => a.Package != s.Package))
            .Select(s => s.Certificates.Select(c => KnownSigners.Value.GetValueOrDefault(c)).FirstOrDefault(k => k is not null) is { } known
                ? known with { Package = s.Package, BySigner = true } : null)
            .OfType<WatchApp>()));

    // Um pacote e, na acessibilidade, o serviço a seguir à barra, que o repete.
    private static readonly Regex PackageText = new(@"(?<![\w.])([A-Za-z]\w*(?:\.\w+)+)(/[^\s,]+)?", RegexOptions.CultureInvariant);

    /// <summary>
    /// Os avisos da auditoria seguem para relatórios e para a Cloud. O número de apps
    /// fica certo, mas o nome de uma app de vigilância não pode ir com eles. Compara com a
    /// lista toda: a auditoria pode ler apps que a verificação não conseguiu ler.
    /// </summary>
    internal static void HideNames(DeviceReport r)
    {
        foreach (var (key, check) in r.SnapshotResults())
        {
            if (!key.StartsWith("security.audit.", StringComparison.Ordinal) || check.Detail is not { } detail) continue;
            var hidden = HideNames(detail, r.WatchApps);
            if (hidden != detail) r.Set(key, check.Status, check.Value, hidden);
        }
    }

    private static string HideNames(string text, IReadOnlyList<WatchApp>? found) => PackageText.Replace(text,
        m => IsWatched(m.Groups[1].Value, found) ? "app por identificar" : m.Value);

    // As apanhadas pela assinatura não estão na lista de nomes: só o relatório as conhece.
    private static bool IsWatched(string package, IReadOnlyList<WatchApp>? found) =>
        Known.Value.ContainsKey(package) || found?.Any(a => a.Package == package) == true;

    /// <summary>
    /// O registo de falhas em bruto também sai do computador. Uma app da lista aparece nele em
    /// muitas formas (processo, classes, ficheiros), por isso não se tenta apagar só o nome.
    /// </summary>
    internal static bool Mentions(string text, IReadOnlyList<WatchApp>? found) =>
        PackageText.Matches(text).Any(m =>
        {
            // A telefonia do Android começa como «com.android.services», que está na lista.
            if (m.Value.StartsWith("com.android.services.telephony", StringComparison.Ordinal)) return false;
            // «com.app.Servico.onCreate»: o pacote é o princípio do nome da classe.
            for (var name = m.Groups[1].Value; name.Contains('.'); name = name[..name.LastIndexOf('.')])
                if (IsWatched(name, found)) return true;
            return false;
        });

    /// <summary>O texto sem as linhas que falam de uma app da lista.</summary>
    internal static string WithoutMentions(string text, IReadOnlyList<WatchApp>? found) =>
        string.Join('\n', text.Split('\n').Where(line => !Mentions(line, found)));
}
