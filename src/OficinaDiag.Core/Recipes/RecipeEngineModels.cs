using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Recipes;

public enum RecipePrecheckStatus { Ok, Warning, Blocked }

public enum RecipeStepRunStatus { Pending, Running, Ok, Warning, Failed, Skipped, Reverted, Interrupted }

public enum RecipeRunStatus
{
    Completed,
    CompletedWithWarnings,
    Failed,
    Cancelled,
    Interrupted,
    RequiresResumeDecision,
}

public enum RecipeEventKind
{
    PlanReady,
    StepStarted,
    StepOk,
    StepWarning,
    StepFailed,
    StepReverted,
    ConfirmationRequested,
    ResumeRequired,
    DeviceMismatch,
    RevertStarted,
    RunFinished,
}

/// <summary>Dados de uma execução. O serial fica na memória e nunca entra no journal.</summary>
public sealed record RecipeRunRequest
{
    public required string TargetSerial { get; init; }
    public required string Model { get; init; }
    public required RecipePlatform Platform { get; init; }
    public IReadOnlyDictionary<string, object?> Inputs { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);
    public IRecipeArtifactResolver? ArtifactResolver { get; init; }
    public string? ResumeRunId { get; init; }
}

/// <summary>Resolve um artifactId do claim para um ficheiro local já verificado.</summary>
public interface IRecipeArtifactResolver
{
    Task<string> ResolveAsync(RecipeArtifactEntry entry, CancellationToken ct = default);
}

/// <summary>Confirmação explícita pedida pelo motor; implementada pela UI, nunca pelo Core.</summary>
public interface IRecipeConfirmer
{
    Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default);
}

public sealed record RecipeConfirmationRequest(
    string RunId,
    Recipe Recipe,
    int StepIndex,
    string ActionId,
    string ConfirmationKey,
    string LabelKey,
    string? ExplainKey,
    DeviceRisk Risk,
    bool CanUndo,
    string? Item = null)
{
    /// <summary>Texto já localizado e específico da execução — usado por ações compostas
    /// que só conhecem a lista concreta depois de lerem o aparelho.</summary>
    public string? CustomText { get; init; }
}

/// <summary>Sondagem mínima para garantir que o alvo físico não mudou entre passos.</summary>
public interface IRecipeDeviceProbe
{
    /// <summary>Devolve o serial presente para o alvo esperado, ou null se ausente/trocado.</summary>
    Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default);
}

public sealed record RecipePrecheckResult(
    int Index,
    string ActionId,
    string LabelKey,
    RecipePrecheckStatus Status,
    string Detail);

public sealed record RecipePlanStep(
    int StepIndex,
    int DisplayIndex,
    string ActionId,
    DeviceRisk Risk,
    bool CanUndo,
    string LabelKey,
    string? ExplainKey,
    string? ConfirmKey,
    string? Item);

public sealed record RecipePlan(
    Recipe Recipe,
    IReadOnlyList<RecipePrecheckResult> Prechecks,
    IReadOnlyList<RecipePlanStep> Steps,
    int? PointOfNoReturnDisplayIndex,
    int EstimatedSeconds)
{
    public bool Blocked => Prechecks.Any(p => p.Status == RecipePrecheckStatus.Blocked);
}

public sealed record RecipeEvent(
    RecipeEventKind Kind,
    string RunId,
    int? StepIndex = null,
    int? DisplayIndex = null,
    string? ActionId = null,
    DeviceRisk? Risk = null,
    string? Detail = null);

public sealed record RecipeStepResult(
    int StepIndex,
    int DisplayIndex,
    string ActionId,
    DeviceRisk Risk,
    RecipeStepRunStatus Status,
    int Attempts,
    bool CanUndo,
    string? Detail = null);

public sealed record RecipeIncompleteRun(
    string RunId,
    DateTimeOffset StartedAt,
    string RecipeId,
    string RecipeVersion,
    string DeviceKey,
    int CompletedSteps);

public sealed record RecipeRunResult(
    RecipeRunStatus Status,
    string RunId,
    IReadOnlyList<RecipeStepResult> Steps,
    string? Error = null,
    RecipeIncompleteRun? IncompleteRun = null,
    string? ManualRevertKey = null)
{
    public bool Success => Status is RecipeRunStatus.Completed or RecipeRunStatus.CompletedWithWarnings;
}

public sealed record RecipeRevertResult(
    string RunId,
    IReadOnlyList<RecipeStepResult> Reverted,
    IReadOnlyList<RecipeStepResult> ManualSteps,
    string? ManualRevertKey,
    string? Error = null)
{
    public bool Success => Error is null;
}
