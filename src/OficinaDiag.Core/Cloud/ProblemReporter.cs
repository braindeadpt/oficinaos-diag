using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OficinaDiag.Security;

namespace OficinaDiag.Cloud;

/// <summary>Uma falha pronta a contar à equipa, já sem nada que identifique alguém.</summary>
public sealed record ProblemReport(
    string Kind, string Program, string Code, string Detail, string? Device, string AppVersion);

/// <summary>
/// Conta à equipa o que falhou no programa. Só com o sim da pessoa, ou quando
/// é ela a escrever. Cada relato passa primeiro pelo disco: um erro que fecha o
/// programa, ou um dia sem Internet, segue no arranque seguinte.
/// </summary>
public sealed partial class ProblemReporter(
    string folder, Func<ProblemReport, CancellationToken, Task<OutboxDeliveryStatus>> send, Func<bool> allowed)
{
    public const string Feedback = "feedback";

    internal const int MaxPending = 20;
    internal const int MaxCode = 160;
    internal const int MaxDetail = 6000;
    private const int MaxDevice = 120;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _flushing = new(1, 1);

    /// <summary>Com o config desviado (provas), os relatos também não tocam nos da pessoa.</summary>
    public static string DefaultFolder => Path.Combine(DiagConfig.IsRootRedirected ? DiagConfig.Root : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OficinaDiag"), "relatos");

    /// <summary>
    /// Guarda o relato e devolve se ficou guardado. A mesma falha conta-se uma
    /// vez por arranque. Nunca rebenta: corre dentro de quem já está a falhar.
    /// </summary>
    public bool Save(ProblemReport report, IEnumerable<string?> secrets)
    {
        try
        {
            var written = report.Kind == Feedback;
            if (!written && !allowed()) return false;
            var clean = Clean(report, secrets);
            if (clean.Code.Length == 0 || clean.Detail.Length == 0) return false;
            Directory.CreateDirectory(folder);
            if (!written)
            {
                if (Directory.GetFiles(folder, "*.json").Length >= MaxPending) return false;
                lock (_told)
                    if (!_told.Add(clean.Kind + "\n" + clean.Program + "\n" + clean.Code)) return false;
            }
            var name = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N")[..8] + ".json";
            // Um envio a decorrer noutra thread apagava um ficheiro ainda a meio: só ganha o nome final completo.
            var path = Path.Combine(folder, name);
            File.WriteAllText(path + ".tmp", LocalProtectedText.Protect(JsonSerializer.Serialize(clean)));
            File.Move(path + ".tmp", path);
            return true;
        }
        catch (Exception ex)
        {
            Log.AppLog.Write("relatos: não ficou guardado (" + ex.GetType().Name + ")");
            return false;
        }
    }

    /// <summary>
    /// Envia o que está guardado: Sent quando não ficou nada por enviar, PermanentFailure
    /// quando o servidor recusou o que uma pessoa escreveu, para não se dizer que seguiu.
    /// </summary>
    public async Task<OutboxDeliveryStatus> FlushAsync(CancellationToken ct = default)
    {
        await _flushing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = OutboxDeliveryStatus.Sent;
            if (!Directory.Exists(folder)) return result;
            foreach (var file in Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal))
            {
                // Quem mudou para «Não» já não envia nem o que estava à espera.
                if (Read(file) is not { } report || report.Kind != Feedback && !allowed()
                    || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > MaxAge)
                {
                    File.Delete(file);
                    continue;
                }
                var status = await send(report, ct).ConfigureAwait(false);
                if (status == OutboxDeliveryStatus.RetryLater) return status;
                if (status == OutboxDeliveryStatus.PermanentFailure && report.Kind == Feedback) result = status;
                File.Delete(file);
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.AppLog.Write("relatos: pasta indisponível (" + ex.GetType().Name + ")");
            return OutboxDeliveryStatus.RetryLater;
        }
        finally { _flushing.Release(); }
    }

    /// <summary>
    /// Onde rebentou, sem nada que mude de computador para computador: é por
    /// este texto que o servidor junta relatos iguais.
    /// </summary>
    public static string CodeOf(Exception ex)
    {
        var cause = ex.GetBaseException();
        foreach (var frame in new StackTrace(cause, false).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (type?.Namespace?.StartsWith("OficinaDiag", StringComparison.Ordinal) != true) continue;
            var name = method!.Name;
            // Métodos async e lambdas vivem em classes geradas, com números que mudam em cada compilação.
            while (type.DeclaringType is { } outer && type.Name.StartsWith('<'))
            {
                if (Generated().Match(type.Name) is { Success: true } inType) name = inType.Groups[1].Value;
                type = outer;
            }
            if (Generated().Match(name) is { Success: true } inName) name = inName.Groups[1].Value;
            return $"{cause.GetType().Name} em {type.Name}.{name}";
        }
        return cause.GetType().Name;
    }

    /// <summary>Falhas de ligação e paragens pedidas pela pessoa não são defeitos do programa.</summary>
    public static bool IsProgramFault(Exception ex) => ex.GetBaseException()
        is not (HttpRequestException or System.Net.Sockets.SocketException or OperationCanceledException);

    internal static ProblemReport Clean(ProblemReport report, IEnumerable<string?> secrets)
    {
        var hidden = secrets.Append(Environment.UserName).Append(Environment.MachineName).ToList();
        string Hide(string text) => (Redactor.RedactText(
            WindowsUser().Replace(text.Replace("\0", ""), "$1utilizador"), hidden) ?? "").Trim();
        var device = report.Device?.Trim();
        if (device is not null)
            // Um modelo como CPH2211 parece um número de série, e é o que se quer saber.
            device = Redactor.RedactText(device, hidden,
                device.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal))!.Trim();
        return report with
        {
            Code = Cut(LongNumber().Replace(Hide(report.Code), "N"), MaxCode),
            Detail = Cut(Hide(report.Detail), MaxDetail),
            Device = string.IsNullOrEmpty(device) ? null : Cut(device, MaxDevice),
        };
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();

    private static ProblemReport? Read(string file)
    {
        try
        {
            return LocalProtectedText.Unprotect(File.ReadAllText(file)) is { } json
                ? JsonSerializer.Deserialize<ProblemReport>(json) : null;
        }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"<(\w+)>")]
    private static partial Regex Generated();

    [GeneratedRegex(@"\d{4,}")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"([A-Za-z]:\\Users\\)[^\\/:*?""<>|\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUser();
}
