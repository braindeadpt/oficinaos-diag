using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OficinaDiag.Recipes;

/// <summary>Passo concluído gravado no journal local, com o desfazer necessário à retoma.</summary>
public sealed record RecipeJournalStep(
    int StepIndex,
    string ActionId,
    string Status,
    string? UndoActionId,
    IReadOnlyDictionary<string, JsonElement> UndoParams,
    IReadOnlyDictionary<string, string> Captures,
    DateTimeOffset At);

public sealed record RecipeJournalStart(
    string RunId,
    string RecipeId,
    string RecipeVersion,
    string DeviceKey,
    IReadOnlyDictionary<string, JsonElement> Inputs,
    DateTimeOffset At,
    string? ManualRevertKey = null,
    string? Product = null,
    string? PlanFingerprint = null);

/// <summary>
/// Journal JSONL de execuções de receitas. Guarda deviceKey e nunca o serial;
/// é a parte estrutural do audit log que permite distinguir crash de fim limpo.
/// </summary>
public sealed class RecipeRunJournal
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly TimeSpan TerminalRetention = TimeSpan.FromDays(90);

    private readonly string _file;
    private readonly Mutex _writeLock;

    public RecipeRunJournal(string? file = null)
    {
        _file = file ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OficinaDiag", "audit", "recipe-runs.jsonl");
        _writeLock = new Mutex(false, MutexName(_file));
    }

    public string FilePath => _file;

    public void Start(
        string runId,
        Recipe recipe,
        string deviceKey,
        IReadOnlyDictionary<string, object?> inputs,
        string planFingerprint)
    {
        Append(new JournalLine
        {
            Type = "start",
            At = DateTimeOffset.UtcNow,
            RunId = runId,
            RecipeId = recipe.Id,
            RecipeVersion = recipe.Version,
            DeviceKey = deviceKey,
            Inputs = inputs.ToDictionary(
                kv => kv.Key,
                kv => JsonSerializer.SerializeToElement(kv.Value),
                StringComparer.Ordinal),
            ManualRevertKey = recipe.Revert.ManualTextKey,
            Product = recipe.Product,
            PlanFingerprint = planFingerprint,
        });
    }

    public void Step(
        string runId,
        Recipe recipe,
        int stepIndex,
        string actionId,
        string status,
        string? undoActionId = null,
        IReadOnlyDictionary<string, JsonElement>? undoParams = null,
        IReadOnlyDictionary<string, string>? captures = null) =>
        Step(runId, recipe.Id, recipe.Version, stepIndex, actionId, status, undoActionId, undoParams, captures);

    public void Step(
        string runId,
        string recipeId,
        string recipeVersion,
        int stepIndex,
        string actionId,
        string status,
        string? undoActionId = null,
        IReadOnlyDictionary<string, JsonElement>? undoParams = null,
        IReadOnlyDictionary<string, string>? captures = null)
    {
        Append(new JournalLine
        {
            Type = "step",
            At = DateTimeOffset.UtcNow,
            RunId = runId,
            RecipeId = recipeId,
            RecipeVersion = recipeVersion,
            StepIndex = stepIndex,
            ActionId = actionId,
            Status = status,
            UndoActionId = undoActionId,
            UndoParams = undoParams is null ? null : new Dictionary<string, JsonElement>(undoParams),
            Captures = captures is null ? null : new Dictionary<string, string>(captures),
        });
    }

    public void Finish(string runId, Recipe recipe, string deviceKey, string status) =>
        Finish(runId, recipe.Id, recipe.Version, deviceKey, status);

    public void Finish(string runId, string recipeId, string recipeVersion, string deviceKey, string status)
    {
        Append(new JournalLine
        {
            Type = "finish",
            At = DateTimeOffset.UtcNow,
            RunId = runId,
            RecipeId = recipeId,
            RecipeVersion = recipeVersion,
            DeviceKey = deviceKey,
            Status = status,
        });
    }

    public RecipeIncompleteRun? FindIncomplete(string recipeId, string deviceKey)
    {
        var open = new Dictionary<string, JournalLine>(StringComparer.Ordinal);
        var completedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in ReadLines())
        {
            if (line.Type == "start" && line.RunId is not null)
            {
                open[line.RunId] = line;
                completedCounts[line.RunId] = 0;
            }
            else if (line.Type == "step" && line.RunId is not null && IsCompletedStep(line.Status))
            {
                completedCounts[line.RunId] = completedCounts.GetValueOrDefault(line.RunId) + 1;
            }
            else if (line.Type == "finish" && line.RunId is not null && IsTerminal(line.Status))
            {
                open.Remove(line.RunId);
            }
        }

        return open.Values
            .Where(l => l.RecipeId == recipeId && l.DeviceKey == deviceKey)
            .OrderByDescending(l => l.At)
            .Select(l => new RecipeIncompleteRun(
                l.RunId!, l.At, l.RecipeId!, l.RecipeVersion!, l.DeviceKey!,
                completedCounts.GetValueOrDefault(l.RunId!)))
            .FirstOrDefault();
    }

    public RecipeJournalStart? GetStart(string runId) => ReadLines()
        .Where(l => l.Type == "start" && l.RunId == runId)
        .OrderByDescending(l => l.At)
        .Select(l => new RecipeJournalStart(
            l.RunId!, l.RecipeId!, l.RecipeVersion!, l.DeviceKey!,
            l.Inputs ?? new Dictionary<string, JsonElement>(), l.At, l.ManualRevertKey,
            l.Product, l.PlanFingerprint))
        .FirstOrDefault();

    public IReadOnlyList<RecipeJournalStep> GetSteps(string runId) => ReadLines()
        .Where(l => l.Type == "step" && l.RunId == runId && l.StepIndex.HasValue)
        .Select(l => new RecipeJournalStep(
            l.StepIndex!.Value,
            l.ActionId!,
            l.Status!,
            l.UndoActionId,
            l.UndoParams ?? new Dictionary<string, JsonElement>(),
            l.Captures ?? new Dictionary<string, string>(),
            l.At))
        .OrderBy(l => l.At)
        .ToList();

    public string? GetTerminalStatus(string runId) => ReadLines()
        .Where(l => l.Type == "finish" && l.RunId == runId && IsTerminal(l.Status))
        .OrderByDescending(l => l.At)
        .Select(l => l.Status)
        .FirstOrDefault();

    /// <summary>
    /// Serializa execução/retoma/desfazer do mesmo aparelho também entre processos.
    /// O ficheiro .lock não guarda dados do aparelho; o nome deriva do deviceKey.
    /// </summary>
    /// <summary>
    /// Exclusão mútua por aparelho. Só a violação de partilha é contenção
    /// transitória — um erro de permissões é permanente e esperar escondia o
    /// problema para sempre; há um teto total para a espera voltar com erro.
    /// </summary>
    public async Task<IDisposable> AcquireDeviceLockAsync(string deviceKey, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetDirectoryName(_file)!, "recipe-locks");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, deviceKey + ".lock");
        var deadline = DateTime.UtcNow + LockWaitBudget;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Teto da espera pelo lock do aparelho — transparência em vez de espera infinita.</summary>
    internal static TimeSpan LockWaitBudget { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Marcador duradouro da travessia do ponto sem retorno — escrito depois
    /// da confirmação e antes do primeiro dispatch na fronteira.</summary>
    public void MarkPointOfNoReturn(string runId) => AppendMarker(runId, "pnr");

    /// <summary>Marcador de início de rollback — a partir daqui a execução é só de recuperação.</summary>
    public void MarkRollbackStarted(string runId) => AppendMarker(runId, "rollback");

    private void AppendMarker(string runId, string type) =>
        Append(new JournalLine { Type = type, At = DateTimeOffset.UtcNow, RunId = runId });

    /// <summary>Verdade se o marcador existe para esta execução.</summary>
    public bool HasMarker(string runId, string type) => ReadLines()
        .Any(l => l.Type == type && l.RunId == runId);

    public static bool IsTerminal(string? status) =>
        status is "completed" or "completed-with-warnings" or "reverted" or "aborted";

    private static bool IsCompletedStep(string? status) => status is "ok" or "warning" or "skipped";

    private void Append(JournalLine line)
    {
        Lock();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            // Um crash a meio de um append deixa uma cauda sem terminar. Se o
            // próximo append se colar a essa cauda, o leitor descarta as DUAS
            // linhas — e a perdida pode ser o start que ancora a recuperação.
            RepararCaudaTruncada();
            File.AppendAllText(_file, JsonSerializer.Serialize(line, JsonOpts) + "\n", Utf8NoBom);
        }
        finally
        {
            try { _writeLock.ReleaseMutex(); } catch { }
        }
    }

    /// <summary>Se o ficheiro não acaba em nova linha, a cauda é um append morto
    /// a meio: isola-se com o terminador para a próxima linha nascer limpa.</summary>
    private void RepararCaudaTruncada()
    {
        try
        {
            if (!File.Exists(_file)) return;
            using var fs = new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (fs.Length == 0) return;
            fs.Seek(-1, SeekOrigin.End);
            if (fs.ReadByte() != '\n')
                fs.WriteByte((byte)'\n');
        }
        catch (IOException)
        {
            // Se não conseguimos reparar, o append seguinte falha da mesma maneira — nada a fazer aqui.
        }
    }

    private IReadOnlyList<JournalLine> ReadLines()
    {
        Lock();
        try
        {
            if (!File.Exists(_file)) return [];
            var result = new List<JournalLine>();
            foreach (var line in File.ReadLines(_file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var parsed = JsonSerializer.Deserialize<JournalLine>(line, JsonOpts);
                    if (parsed?.Type is not null) result.Add(parsed);
                }
                catch (JsonException)
                {
                    // Uma linha truncada por crash é ignorada; as linhas anteriores continuam válidas.
                }
            }
            return PruneTerminalRuns(result);
        }
        finally
        {
            try { _writeLock.ReleaseMutex(); } catch { }
        }
    }

    /// <summary>
    /// Runs terminadas seguem a retenção de 90 dias do audit log. Runs incompletas
    /// ficam sempre: são a única evidência estrutural que permite retomar ou desfazer.
    /// </summary>
    private List<JournalLine> PruneTerminalRuns(List<JournalLine> lines)
    {
        var cutoff = DateTimeOffset.UtcNow - TerminalRetention;
        var expiredRuns = lines
            .Where(l => l.Type == "finish" && l.RunId is not null && IsTerminal(l.Status) && l.At < cutoff)
            .Select(l => l.RunId!)
            .ToHashSet(StringComparer.Ordinal);
        if (expiredRuns.Count == 0) return lines;

        var kept = lines.Where(l => l.RunId is null || !expiredRuns.Contains(l.RunId)).ToList();
        var tmp = _file + ".prune";
        File.WriteAllLines(tmp, kept.Select(l => JsonSerializer.Serialize(l, JsonOpts)), Utf8NoBom);
        File.Move(tmp, _file, true);
        return kept;
    }

    /// <summary>Se o mutex não cede, seguir sem ele corrompia o ficheiro entre
    /// aparelhos — falhar em alto é recuperável, JSON entrelaçado não.</summary>
    private void Lock()
    {
        if (!_writeLock.WaitOne(TimeSpan.FromSeconds(2)))
            throw new IOException("journal das receitas ocupado por outro processo");
    }

    private static string MutexName(string file) =>
        "OficinaDiagRecipeJournal-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file))));

    private sealed class JournalLine
    {
        public string? Type { get; set; }
        public DateTimeOffset At { get; set; }
        public string? RunId { get; set; }
        public string? RecipeId { get; set; }
        public string? RecipeVersion { get; set; }
        public string? DeviceKey { get; set; }
        public Dictionary<string, JsonElement>? Inputs { get; set; }
        public int? StepIndex { get; set; }
        public string? ActionId { get; set; }
        public string? Status { get; set; }
        public string? UndoActionId { get; set; }
        public Dictionary<string, JsonElement>? UndoParams { get; set; }
        public Dictionary<string, string>? Captures { get; set; }
        public string? ManualRevertKey { get; set; }
        public string? Product { get; set; }
        public string? PlanFingerprint { get; set; }
    }
}
