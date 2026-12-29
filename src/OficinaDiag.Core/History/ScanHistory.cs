using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Security;

namespace OficinaDiag.History;

public enum HistorySaveResult { Failed, MissingScan, Saved, Conflict }

/// <summary>Local JSON-lines history of past scans — offline, no account.</summary>
public sealed class ScanHistory
{
    private readonly string _file;

    /// <summary>
    /// Append+poda intercalados por duas instâncias (ex.: app + segundo
    /// processo) perdiam linhas: a poda lia o ficheiro, outro processo
    /// escrevia, o Move sobrescrevia a linha nova. Um named mutex (nome
    /// derivado do caminho, ver <see cref="LockNameFor"/>) torna a sequência
    /// atómica entre processos — e só entre os que partilham o ficheiro.
    /// </summary>
    private readonly Mutex _writeLock;

    public ScanHistory(string? file = null)
    {
        _file = file ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OficinaDiag", "history.jsonl");
        _writeLock = new Mutex(initiallyOwned: false, LockNameFor(_file));
        MigrarExistentes();
    }

    /// <summary>
    /// Nome do mutex derivado do caminho: duas instâncias sobre o mesmo
    /// histórico contendem (é o que serializa append+poda entre processos),
    /// mas dois históricos diferentes não se bloqueiam um ao outro.
    /// </summary>
    internal static string LockNameFor(string file)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file)));
        return "OficinaDiag.ScanHistory." + Convert.ToHexString(hash, 0, 8);
    }

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    private static string Encode(DeviceReport report) =>
        LocalProtectedText.Protect(JsonSerializer.Serialize(report, Opts));

    private static DeviceReport? Decode(string line)
    {
        var plaintext = LocalProtectedText.Unprotect(line);
        return plaintext is null ? null : JsonSerializer.Deserialize<DeviceReport>(plaintext);
    }

    /// <summary>
    /// Históricos antigos eram JSONL em claro. A migração protege cada linha
    /// no arranque; linhas corrompidas também ficam protegidas e continuam a
    /// ser ignoradas pelo parser na leitura.
    /// </summary>
    private void MigrarExistentes()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_file)) return;
        if (!TryLock(TimeSpan.FromSeconds(5))) return;
        try
        {
            var lines = File.ReadAllLines(_file);
            var changed = false;
            for (var i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]) || LocalProtectedText.IsProtected(lines[i])) continue;
                lines[i] = LocalProtectedText.Protect(lines[i]);
                changed = true;
            }
            if (!changed) return;
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* migração best-effort — a próxima escrita volta a tentar */ }
        finally { try { _writeLock.ReleaseMutex(); } catch { } }
    }

    /// <summary>
    /// Mutex com timeout: uma instância presa não pode congelar a UI. Dono
    /// anterior morto com o mutex lança AbandonedMutexException — a posse
    /// passa para nós e o trabalho continua.
    /// </summary>
    private bool TryLock(TimeSpan timeout)
    {
        try { return _writeLock.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    /// <summary>
    /// Dias de retenção do histórico (RGPD, Opções). 0 = sem limite. Aplica-se
    /// na escrita e na leitura, para baixar o limite ter efeito imediato.
    /// </summary>
    public int RetentionDays { get; set; }

    public void Add(DeviceReport report)
    {
        if (!TryLock(TimeSpan.FromSeconds(5))) return; // outra instância presa — não bloqueia
        try { AppendLocked(report); }
        finally { _writeLock.ReleaseMutex(); }
    }

    private void AppendLocked(DeviceReport report)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.AppendAllText(_file, Encode(report) + Environment.NewLine);
        report.PendingManualHistory = false;
        report.ManualRevision = ManualRevision(report);
        PruneExpired();
        Prune();
    }

    private static bool Separate(string key) => key.Equals("service.delivery", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("service.quote.", StringComparison.OrdinalIgnoreCase);

    // Só compara os campos escritos pela inspeção. Orçamento, entrega e
    // manutenção podem mudar em paralelo e têm gravações próprias.
    private static string ManualRevision(DeviceReport report) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Results = report.SnapshotResults().Where(p => !Separate(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal),
            NotesByZone = report.ChecklistNotes.OrderBy(p => p.Key, StringComparer.Ordinal),
            report.Notes, report.Purpose, report.PhotoPaths,
        }, Opts)));

    /// <summary>O primeiro trabalho manual confirmado pode existir sem scan USB.</summary>
    public HistorySaveResult SaveManualReport(DeviceReport report) =>
        UpdateService(report, saved =>
        {
            // Uma inspeção posterior não pode desfazer a manutenção, a entrega
            // ou as alterações do orçamento já gravadas noutra janela.
            foreach (var key in saved.Results.Keys.Where(k => !Separate(k)).ToList()) saved.Remove(key);
            foreach (var (key, check) in report.SnapshotResults())
                if (!Separate(key)) saved.Set(key, check.Status, check.Value, check.Detail);
            saved.ChecklistNotes.Clear();
            foreach (var (key, note) in report.ChecklistNotes) saved.ChecklistNotes[key] = note;
            saved.Purpose = report.Purpose;
            saved.Notes = report.Notes;
            saved.PhotoPaths.Clear();
            saved.PhotoPaths.AddRange(report.PhotoPaths);
        }, allowFirstSave: true, checkRevision: true);

    /// <summary>Uma manutenção não deve substituir notas ou entregas de outra janela.</summary>
    public HistorySaveResult SaveMaintenance(DeviceReport report)
    {
        if (report.Maintenance is not { } maintenance) return HistorySaveResult.Failed;
        return UpdateService(report, saved => saved.Maintenance = maintenance, allowFirstSave: true);
    }

    /// <summary>
    /// Regrava a entrada de histórico que corresponde a este relatório.
    /// Os resultados manuais (checklist, teste no ecrã, bancada, perfil de
    /// desempenho) são gravados DEPOIS do scan — sem isto a cópia em disco
    /// ficava congelada no momento do scan e o antes/depois não via o
    /// "antes" da manutenção. Casa por CollectedAt+serial (o timestamp do
    /// scan é único); tmp+rename como no Add — crash a meio não trunca.
    /// Devolve true se uma entrada foi atualizada.
    /// </summary>
    public bool Update(DeviceReport report) => Rewrite(report, null) == HistorySaveResult.Saved;

    /// <summary>
    /// Só assinala a entrega no ecrã depois de gravar. Uma segunda janela pode
    /// ter registado a mesma entrega ou alterado o diagnóstico entretanto.
    /// </summary>
    public HistorySaveResult MarkDelivered(DeviceReport report, string date)
    {
        if (string.IsNullOrWhiteSpace(date)) return HistorySaveResult.Failed;
        const string key = "service.delivery";
        const string detail = "Aparelho entregue ao cliente";
        var result = UpdateService(report, saved =>
        {
            date = DeliveryPlanner.DeliveryDate(saved) ?? date;
            saved.Set(key, "info", date, detail);
        });
        if (result == HistorySaveResult.Saved) report.Set(key, "info", date, detail);
        return result;
    }

    /// <summary>A nota de orçamento não pode apagar uma entrega gravada noutra janela.</summary>
    public HistorySaveResult SaveQuoteItem(DeviceReport report, string hardwareKey, string? title, string? detail = null)
    {
        var key = ResolutionPlanner.QuoteKey(hardwareKey);
        void Apply(DeviceReport target)
        {
            if (title is null) target.Remove(key);
            else target.Set(key, "info", title, detail);
        }
        var result = UpdateService(report, Apply);
        if (result == HistorySaveResult.Saved) Apply(report);
        return result;
    }

    private HistorySaveResult UpdateService(DeviceReport report, Action<DeviceReport> amendSaved,
        bool allowFirstSave = false, bool checkRevision = false)
    {
        try { return Rewrite(report, amendSaved, allowFirstSave, checkRevision); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return HistorySaveResult.Failed;
        }
    }

    private HistorySaveResult Rewrite(DeviceReport report, Action<DeviceReport>? amendSaved,
        bool allowFirstSave = false, bool checkRevision = false)
    {
        if (!TryLock(TimeSpan.FromSeconds(5))) return HistorySaveResult.Failed;
        try
        {
            if (allowFirstSave && report.PendingManualHistory)
            {
                AppendLocked(report);
                return HistorySaveResult.Saved;
            }
            string[] lines;
            try { lines = File.ReadAllLines(_file); }
            catch (FileNotFoundException) { return HistorySaveResult.MissingScan; }
            catch (DirectoryNotFoundException) { return HistorySaveResult.MissingScan; }
            var found = false;
            string? nextRevision = null;
            for (var i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                DeviceReport? r = null;
                try { r = Decode(lines[i]); }
                catch { /* linha corrompida — fica como está */ }
                if (r is null || r.CollectedAt != report.CollectedAt) continue;
                if (!string.Equals(r.Device.Serial, report.Device.Serial,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (checkRevision && report.ManualRevision != ManualRevision(r))
                    return HistorySaveResult.Conflict;
                var updated = amendSaved is null ? report : r;
                amendSaved?.Invoke(updated);
                lines[i] = Encode(updated);
                if (checkRevision || amendSaved is null) nextRevision = ManualRevision(updated);
                found = true;
                break; // uma entrada por scan — o timestamp é único
            }
            if (!found) return HistorySaveResult.MissingScan;
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, _file, overwrite: true);
            if (nextRevision is not null) report.ManualRevision = nextRevision;
            return HistorySaveResult.Saved;
        }
        finally { _writeLock.ReleaseMutex(); }
    }

    /// <summary>Remove entradas mais velhas que a retenção. Chamar com o lock tomado.</summary>
    private void PruneExpired()
    {
        if (RetentionDays <= 0) return;
        try
        {
            if (!File.Exists(_file)) return;
            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
            var keep = new List<string>();
            var changed = false;
            foreach (var line in File.ReadLines(_file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var r = Decode(line);
                    if (r is not null && r.CollectedAt < cutoff) { changed = true; continue; }
                }
                catch { /* linha corrompida cai fora na mesma */ changed = true; continue; }
                keep.Add(line);
            }
            if (!changed) return;
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, keep);
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* poda falhou — fica para a próxima escrita */ }
    }

    /// <summary>RGPD: apaga o histórico local inteiro (IMT/seriais de clientes).</summary>
    public void ClearAll()
    {
        if (!TryLock(TimeSpan.FromSeconds(5))) return;
        try { if (File.Exists(_file)) File.Delete(_file); }
        catch { /* sem disco — nada a apagar */ }
        finally { try { _writeLock.ReleaseMutex(); } catch { } }
    }

    /// <summary>
    /// Cap do ficheiro — os crash logs dentro dos relatórios podem fazer cada
    /// linha pesar ~1MB; sem poda o ficheiro crescia sem limite. Ficam as
    /// entradas mais recentes dentro de ~8MB.
    /// </summary>
    private void Prune()
    {
        const long maxBytes = 8 * 1024 * 1024;
        try
        {
            var info = new FileInfo(_file);
            if (!info.Exists || info.Length <= maxBytes) return;
            // Linhas mais recentes primeiro, até ao teto.
            var tail = new List<string>();
            var acc = 0L;
            foreach (var l in File.ReadLines(_file).Reverse())
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                if ((acc += Encoding.UTF8.GetByteCount(l) + 1) > maxBytes) break;
                tail.Add(l);
            }
            tail.Reverse();
            // tmp+rename — crash a meio da poda não destrói o histórico.
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, tail);
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* poda falhou — fica para a próxima vez */ }
    }

    public IReadOnlyList<DeviceReport> All()
    {
        // Ler a meio de uma poda noutro processo apanhava linhas truncadas.
        // Se o lock não vier em 5 s lê na mesma: as linhas são append-only e
        // as truncadas caem no try/catch do parser — melhor que UI congelada.
        var locked = TryLock(TimeSpan.FromSeconds(5));
        try
        {
            var list = new List<DeviceReport>();
            if (!File.Exists(_file)) return list;
            foreach (var line in File.ReadLines(_file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var r = Decode(line);
                    if (r is not null)
                    {
                        r.ManualRevision = ManualRevision(r);
                        list.Add(r);
                    }
                }
                catch { /* linha corrompida — ignora */ }
            }
            // Retenção aplicada também na leitura: mudar 90 → 30 dias nas
            // Opções tem de esconder já o que passou do limite.
            if (RetentionDays > 0)
            {
                var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
                list.RemoveAll(r => r.CollectedAt < cutoff);
            }
            return list;
        }
        finally { if (locked) _writeLock.ReleaseMutex(); }
    }

    /// <summary>Scans anteriores de um serial, mais antigo primeiro — base do antes/depois.</summary>
    public IReadOnlyList<DeviceReport> ForSerial(string serial) =>
        All()
            .Where(r => string.Equals(r.Device.Serial, serial, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.CollectedAt)
            .ToList();

    /// <summary>
    /// Nota quando o serial da célula mudou desde o scan anterior do mesmo
    /// aparelho: em iOS esse serial não se repete, logo é bateria trocada.
    /// </summary>
    public string? BatterySwappedSince(string serial, string? batterySerial)
    {
        if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(batterySerial))
            return null;
        var previous = All()
            .Where(r => string.Equals(r.Device.Serial, serial, StringComparison.OrdinalIgnoreCase))
            .Where(r => r.Results.TryGetValue("battery.serial", out var c)
                && !string.IsNullOrWhiteSpace(c.Value))
            .OrderByDescending(r => r.CollectedAt)
            .FirstOrDefault();
        if (previous is null) return null;
        var old = previous.Results["battery.serial"].Value!;
        return string.Equals(old.Trim(), batterySerial.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null
            : $"bateria substituída desde o scan de {previous.CollectedAt:dd-MM-yyyy}";
    }

    /// <summary>Battery capacity trend for a serial — the fun longitudinal stat.</summary>
    public IReadOnlyList<(DateTimeOffset at, string capacity)> BatteryTrend(string serial) =>
        All()
            .Where(r => string.Equals(r.Device.Serial, serial, StringComparison.OrdinalIgnoreCase)
                && r.Results.TryGetValue("battery.capacity", out _))
            .Select(r => (at: r.CollectedAt, capacity: r.Results["battery.capacity"].Value ?? "?"))
            .OrderBy(t => t.at)
            .ToList();
}
