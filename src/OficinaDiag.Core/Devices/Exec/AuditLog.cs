using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OficinaDiag.Security;

namespace OficinaDiag.Devices.Exec;

/// <summary>
/// Registo local das execuções que alteram o equipamento. JSON Lines, um
/// ficheiro ativo pequeno e rotação por tamanho; os argumentos passam pelo
/// Redactor antes de tocar no disco. Não há UI — este registo é a base da
/// retoma/reversão auditável das receitas.
/// </summary>
public sealed class AuditLog : IDeviceAuditSink
{
    internal const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _dir;
    private readonly string _activeFile;
    private readonly Mutex _writeLock;

    /// <summary>Instância da app — preguiçosa: o diretório só é criado na primeira escrita.</summary>
    public static AuditLog Default { get; } = new();

    public AuditLog(string? directory = null)
    {
        _dir = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OficinaDiag", "audit");
        _activeFile = Path.Combine(_dir, "audit.jsonl");
        _writeLock = new Mutex(initiallyOwned: false, LockNameFor(_activeFile));
    }

    /// <summary>Mesma retenção configurada para o histórico local. 0 = sem limite.</summary>
    public int RetentionDays { get; set; } = 90;

    internal string ActiveFile => _activeFile;

    public void Write(DeviceAuditEntry entry)
    {
        if (!TryLock(TimeSpan.FromSeconds(2))) return;
        try
        {
            Directory.CreateDirectory(_dir);
            PruneExpired();
            RotateIfNeeded();
            File.AppendAllText(_activeFile, Serialize(entry) + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
        finally
        {
            try { _writeLock.ReleaseMutex(); } catch { }
        }
    }

    private static string Serialize(DeviceAuditEntry entry)
    {
        var sensitive = new[] { entry.Target };
        var payload = new
        {
            at = entry.At,
            command = entry.CommandId,
            risk = entry.Risk.ToString(),
            target = entry.Target is null ? null : Redactor.MaskValue(entry.Target),
            arguments = MaskArguments(entry.Arguments, sensitive),
            result = new
            {
                completed = entry.Completed,
                exitCode = entry.ExitCode,
                timedOut = entry.TimedOut,
                cancelled = entry.Cancelled,
                rejected = entry.Rejected,
                rejectReason = entry.RejectReason,
            },
            undo = entry.Undo is null ? null : new
            {
                command = entry.Undo.CommandId,
                arguments = MaskArguments(entry.Undo.Arguments, sensitive),
            },
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private static Dictionary<string, string?> MaskArguments(
        IReadOnlyDictionary<string, string?> arguments, IEnumerable<string?> sensitive) =>
        arguments.ToDictionary(
            kv => kv.Key,
            kv => Redactor.RedactText(kv.Value, sensitive),
            StringComparer.Ordinal);

    private void RotateIfNeeded()
    {
        var info = new FileInfo(_activeFile);
        if (!info.Exists || info.Length == 0 || info.Length < MaxFileBytes) return;
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var rotated = Path.Combine(_dir, $"audit-{stamp}.jsonl");
        var n = 0;
        while (File.Exists(rotated))
            rotated = Path.Combine(_dir, $"audit-{stamp}-{++n}.jsonl");
        File.Move(_activeFile, rotated);
    }

    /// <summary>
    /// Poda por data da entrada, não pela data do ficheiro: um ficheiro ativo
    /// pequeno não pode reter para sempre uma linha que já passou da retenção.
    /// Linhas corrompidas caem fora — em privacidade, duvidoso não se conserva.
    /// </summary>
    private void PruneExpired()
    {
        if (RetentionDays <= 0 || !Directory.Exists(_dir)) return;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
        foreach (var file in Directory.EnumerateFiles(_dir, "audit*.jsonl"))
        {
            try
            {
                var keep = new List<string>();
                var changed = false;
                foreach (var line in File.ReadLines(file))
                {
                    if (TryReadAt(line, out var at) && at >= cutoff) keep.Add(line);
                    else changed = true;
                }
                if (!changed) continue;
                if (keep.Count == 0 && !string.Equals(file, _activeFile, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    continue;
                }
                var tmp = file + ".tmp";
                File.WriteAllLines(tmp, keep, Encoding.UTF8);
                File.Move(tmp, file, overwrite: true);
            }
            catch { /* a poda volta a tentar na próxima escrita */ }
        }
    }

    private static bool TryReadAt(string line, out DateTimeOffset at)
    {
        at = default;
        if (string.IsNullOrWhiteSpace(line)) return false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty("at", out var prop)
                && prop.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(prop.GetString(), out at);
        }
        catch (JsonException) { return false; }
    }

    private bool TryLock(TimeSpan timeout)
    {
        try { return _writeLock.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private static string LockNameFor(string file)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file)));
        return "OficinaDiag.AuditLog." + Convert.ToHexString(hash, 0, 8);
    }
}
