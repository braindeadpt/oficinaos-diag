using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Recipes;

/// <summary>
/// Motor das receitas. Não conhece UI nem Cloud: executa exclusivamente através
/// do DeviceExec, pede confirmações por interface e grava a retoma sem serial.
/// </summary>
public sealed class RecipeEngine
{
    private static readonly Regex InputToken = new(@"\{input:([A-Za-z0-9_-]{1,64})\}", RegexOptions.Compiled);
    private static readonly Regex CaptureToken = new(@"\{capture:([A-Za-z0-9_-]{1,64})\}", RegexOptions.Compiled);
    private static readonly Regex NumberInOutput = new(@"-?\d+(?:\.\d+)?", RegexOptions.Compiled);

    private readonly DeviceExec _exec;
    private readonly ILicenseGate _licenseGate;
    private readonly RecipeRunJournal _journal;
    private readonly IRecipeDeviceProbe _probe;
    private readonly RecipeActionRegistry _registry;

    public RecipeEngine(
        DeviceExec exec,
        ILicenseGate? licenseGate = null,
        RecipeRunJournal? journal = null,
        IRecipeDeviceProbe? probe = null,
        RecipeActionRegistry? registry = null)
    {
        _exec = exec;
        _licenseGate = licenseGate ?? FreeLicenseGate.Instance;
        _journal = journal ?? new RecipeRunJournal();
        _registry = registry ?? RecipeActionRegistry.Default;
        _probe = probe ?? new AdbRecipeDeviceProbe(exec);
    }

    /// <summary>Plano legível. Só executa as prechecks, todas de leitura por validação do loader.</summary>
    public async Task<RecipePlan> PlanAsync(
        Recipe recipe,
        RecipeRunRequest request,
        CancellationToken ct = default)
    {
        var prepared = Prepare(recipe, request);
        var prechecks = await RunPrechecksAsync(recipe, request, prepared.Inputs, ct).ConfigureAwait(false);
        var steps = prepared.Steps.Select(r => new RecipePlanStep(
            r.ManifestIndex,
            r.DisplayIndex,
            r.Step.Action,
            _registry.Require(r.Step.Action).Risk,
            r.Step.Undo is not null,
            r.Step.LabelKey,
            r.Step.ExplainKey,
            r.Step.ConfirmKey,
            r.Item)).ToList();
        int? pnrDisplay = null;
        if (recipe.PointOfNoReturn.HasValue)
        {
            pnrDisplay = prepared.Steps
                .Where(s => s.ManifestIndex >= recipe.PointOfNoReturn.Value)
                .Select(s => (int?)s.DisplayIndex)
                .FirstOrDefault();
        }
        var plan = new RecipePlan(recipe, prechecks, steps, pnrDisplay, recipe.EstimatedSeconds);
        return plan;
    }

    public async Task<RecipeRunResult> RunAsync(
        Recipe recipe,
        RecipeRunRequest request,
        IRecipeConfirmer confirmer,
        IProgress<RecipeEvent>? progress = null,
        CancellationToken ct = default)
    {
        ValidateRequest(recipe, request);
        var productKey = recipe.Product ?? recipe.Id;
        var deviceKey = RecipeDeviceKey.Compute(productKey, request.TargetSerial, request.Model);
        var incomplete = _journal.FindIncomplete(recipe.Id, deviceKey);
        if (incomplete is not null && request.ResumeRunId != incomplete.RunId)
        {
            progress?.Report(new RecipeEvent(RecipeEventKind.ResumeRequired, incomplete.RunId,
                Detail: "execução incompleta"));
            return new RecipeRunResult(
                RecipeRunStatus.RequiresResumeDecision,
                incomplete.RunId,
                [],
                IncompleteRun: incomplete);
        }

        var effectiveRequest = request;
        var resuming = request.ResumeRunId is not null;
        RecipeJournalStart? journalStart = null;
        if (resuming)
        {
            journalStart = _journal.GetStart(request.ResumeRunId!);
            if (journalStart is null || journalStart.RecipeId != recipe.Id || journalStart.DeviceKey != deviceKey)
            {
                return new RecipeRunResult(RecipeRunStatus.Failed, request.ResumeRunId!, [], "retoma inválida");
            }
            if (request.Inputs.Count == 0 && journalStart.Inputs.Count > 0)
            {
                effectiveRequest = request with
                {
                    Inputs = journalStart.Inputs.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal),
                };
            }
        }

        var prepared = Prepare(recipe, effectiveRequest);
        var runId = resuming ? request.ResumeRunId! : Guid.NewGuid().ToString("N");
        var plan = await BuildPlanAsync(recipe, effectiveRequest, prepared, ct).ConfigureAwait(false);
        progress?.Report(new RecipeEvent(RecipeEventKind.PlanReady, runId));
        if (plan.Blocked)
        {
            return new RecipeRunResult(RecipeRunStatus.Failed, runId,
                PendingResults(prepared.Steps), "pré-verificação bloqueante falhou");
        }

        if (!resuming)
            _journal.Start(runId, recipe, deviceKey, prepared.Inputs);

        LicenseClaim claim;
        try
        {
            claim = await _licenseGate.ClaimAsync(recipe, deviceKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _journal.Finish(runId, recipe, deviceKey, "aborted");
            return new RecipeRunResult(RecipeRunStatus.Failed, runId,
                PendingResults(prepared.Steps), "claim falhou: " + ex.Message);
        }

        var results = PendingResults(prepared.Steps).ToList();
        var journalSteps = resuming ? _journal.GetSteps(runId) : [];
        var completedIndexes = journalSteps
            .Where(s => s.Status is "ok" or "warning" or "skipped" or "reverted")
            .Select(s => s.StepIndex)
            .ToHashSet();
        var captures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in journalSteps)
            foreach (var capture in step.Captures)
                captures[capture.Key] = capture.Value;

        if (resuming && !await SameDeviceAsync(request.TargetSerial, runId, null, progress, ct).ConfigureAwait(false))
        {
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "o aparelho mudou ou desapareceu antes da retoma");
        }
        if (resuming && !await VerifyLastCompletedBeforeResumeAsync(
                recipe, effectiveRequest, prepared, completedIndexes, captures, claim.Artifacts, runId, deviceKey, ct).ConfigureAwait(false))
        {
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "a verificação do último passo concluído falhou na retoma");
        }

        var undoable = new List<ExecutedUndo>();
        var crossedPointOfNoReturn = false;
        var sawWarning = false;

        foreach (var runtime in prepared.Steps)
        {
            var resultIndex = runtime.DisplayIndex;
            if (completedIndexes.Contains(runtime.DisplayIndex))
            {
                SetResult(results, resultIndex, RecipeStepRunStatus.Skipped, 0, runtime.Step.Undo is not null, "já concluído");
                continue;
            }

            if (!await SameDeviceAsync(request.TargetSerial, runId, runtime, progress, ct).ConfigureAwait(false))
            {
                _journal.Finish(runId, recipe, deviceKey, "interrupted");
                return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                    "o aparelho mudou ou desapareceu", ManualRevertKey: recipe.Revert.ManualTextKey);
            }
            if (ct.IsCancellationRequested)
            {
                return await StopBeforeOrAfterPointAsync(
                    recipe, request, runId, deviceKey, runtime, results, undoable, claim,
                    crossedPointOfNoReturn, progress).ConfigureAwait(false);
            }

            if (runtime.Step.When is not null && runtime.Step.When.IsCapture &&
                !EvaluateCondition(runtime.Step.When, prepared.Inputs, captures))
            {
                SetResult(results, resultIndex, RecipeStepRunStatus.Skipped, 0, runtime.Step.Undo is not null, "condição não cumprida");
                _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "skipped");
                continue;
            }

            foreach (var requiredCapture in runtime.Step.RequiresCaptures)
            {
                if (!captures.ContainsKey(requiredCapture))
                {
                    SetResult(results, resultIndex, RecipeStepRunStatus.Failed, 0, runtime.Step.Undo is not null,
                        "captura em falta: " + requiredCapture);
                    _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "failed");
                    _journal.Finish(runId, recipe, deviceKey, "interrupted");
                    return new RecipeRunResult(RecipeRunStatus.Failed, runId, results,
                        "captura em falta: " + requiredCapture, ManualRevertKey: recipe.Revert.ManualTextKey);
                }
            }

            DeviceCommand command;
            DeviceCommand? undoCommand = null;
            IReadOnlyDictionary<string, JsonElement> substituted;
            IReadOnlyDictionary<string, JsonElement>? undoParams = null;
            try
            {
                substituted = SubstituteParams(runtime.Step.Params, prepared.Inputs, captures, runtime.Item);
                command = await BuildCommandAsync(runtime.Step.Action, substituted,
                    claim.Artifacts, effectiveRequest.ArtifactResolver, ct).ConfigureAwait(false);
                if (runtime.Step.Undo is not null)
                {
                    undoParams = SubstituteParams(runtime.Step.Undo.Params, prepared.Inputs, captures, runtime.Item);
                    undoCommand = await BuildCommandAsync(runtime.Step.Undo.Action, undoParams,
                        claim.Artifacts, effectiveRequest.ArtifactResolver, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SetResult(results, resultIndex, RecipeStepRunStatus.Failed, 0, runtime.Step.Undo is not null, ex.Message);
                _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "failed");
                _journal.Finish(runId, recipe, deviceKey, "interrupted");
                return new RecipeRunResult(RecipeRunStatus.Failed, runId, results,
                    "passo inválido antes de escrever: " + ex.Message, ManualRevertKey: recipe.Revert.ManualTextKey);
            }

            var definition = _registry.Require(runtime.Step.Action);
            if (runtime.Step.ConfirmKey is not null || definition.Risk == DeviceRisk.Destrutivo)
            {
                var confirmationKey = runtime.Step.ConfirmKey ?? "recipe.confirm.destructive";
                progress?.Report(new RecipeEvent(RecipeEventKind.ConfirmationRequested, runId,
                    runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk));
                bool confirmed;
                try
                {
                    confirmed = await confirmer.ConfirmAsync(new RecipeConfirmationRequest(
                        runId, recipe, runtime.ManifestIndex, runtime.Step.Action, confirmationKey,
                        runtime.Step.LabelKey, runtime.Step.ExplainKey, definition.Risk,
                        undoCommand is not null), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    confirmed = false;
                }
                if (!confirmed)
                {
                    return await StopBeforeOrAfterPointAsync(
                        recipe, request, runId, deviceKey, runtime, results, undoable, claim,
                        crossedPointOfNoReturn, progress).ConfigureAwait(false);
                }
            }

            if (recipe.PointOfNoReturn.HasValue && runtime.ManifestIndex >= recipe.PointOfNoReturn.Value)
                crossedPointOfNoReturn = true;

            progress?.Report(new RecipeEvent(RecipeEventKind.StepStarted, runId,
                runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk));

            var outcome = await ExecuteStepWithRetriesAsync(
                recipe, request, runtime, command, prepared.Inputs, captures, claim.Artifacts,
                runId, deviceKey, undoCommand, ct).ConfigureAwait(false);

            if (outcome.Cancelled)
            {
                return await StopBeforeOrAfterPointAsync(
                    recipe, request, runId, deviceKey, runtime, results, undoable, claim,
                    crossedPointOfNoReturn, progress).ConfigureAwait(false);
            }

            if (outcome.Success)
            {
                foreach (var capture in outcome.Captures) captures[capture.Key] = capture.Value;
                if (undoCommand is not null)
                    undoable.Add(new ExecutedUndo(runtime, undoCommand));
                SetResult(results, resultIndex, RecipeStepRunStatus.Ok, outcome.Attempts, undoCommand is not null);
                _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "ok",
                    runtime.Step.Undo?.Action, undoParams, outcome.Captures);
                progress?.Report(new RecipeEvent(RecipeEventKind.StepOk, runId,
                    runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk));
                continue;
            }

            if (runtime.Step.OnFail.Kind == RecipeOnFailKind.Warn)
            {
                sawWarning = true;
                if (undoCommand is not null)
                    undoable.Add(new ExecutedUndo(runtime, undoCommand));
                SetResult(results, resultIndex, RecipeStepRunStatus.Warning, outcome.Attempts, undoCommand is not null, outcome.Detail);
                _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "warning",
                    runtime.Step.Undo?.Action, undoParams, outcome.Captures);
                progress?.Report(new RecipeEvent(RecipeEventKind.StepWarning, runId,
                    runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk, outcome.Detail));
                continue;
            }

            SetResult(results, resultIndex, RecipeStepRunStatus.Failed, outcome.Attempts, undoCommand is not null, outcome.Detail);
            _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "failed",
                runtime.Step.Undo?.Action, undoParams, outcome.Captures);
            progress?.Report(new RecipeEvent(RecipeEventKind.StepFailed, runId,
                runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk, outcome.Detail));

            if (!crossedPointOfNoReturn) await SafeAbortAsync(claim, ct).ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Failed, runId, results, outcome.Detail,
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        string? completionError = null;
        try
        {
            await _licenseGate.CompleteAsync(claim, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            completionError = "complete falhou: " + ex.Message;
        }

        var status = completionError is not null
            ? RecipeRunStatus.Failed
            : sawWarning ? RecipeRunStatus.CompletedWithWarnings : RecipeRunStatus.Completed;
        _journal.Finish(runId, recipe, deviceKey,
            sawWarning ? "completed-with-warnings" : "completed");
        progress?.Report(new RecipeEvent(RecipeEventKind.RunFinished, runId));
        return new RecipeRunResult(status, runId, results, completionError,
            ManualRevertKey: recipe.Revert.ManualTextKey);
    }

    /// <summary>
    /// Desfaz em ordem inversa usando os desfazer gravados no journal. O serial
    /// não é persistido por privacidade, por isso o alvo atual é fornecido pelo chamador.
    /// </summary>
    public async Task<RecipeRevertResult> RevertAsync(
        string runId,
        string target,
        IReadOnlyList<RecipeArtifactEntry>? artifacts = null,
        IRecipeArtifactResolver? artifactResolver = null,
        IProgress<RecipeEvent>? progress = null,
        CancellationToken ct = default)
    {
        var start = _journal.GetStart(runId);
        if (start is null) return new RecipeRevertResult(runId, [], [], null, "runId desconhecido");
        var journalSteps = _journal.GetSteps(runId)
            .Where(s => s.Status is "ok" or "warning")
            .OrderByDescending(s => s.StepIndex)
            .ToList();
        var reverted = new List<RecipeStepResult>();
        var manual = new List<RecipeStepResult>();
        var display = 0;
        progress?.Report(new RecipeEvent(RecipeEventKind.RevertStarted, runId));

        foreach (var step in journalSteps)
        {
            var definition = _registry.Require(step.ActionId);
            var risk = definition.Risk;
            if (risk == DeviceRisk.Leitura) continue;
            if (step.UndoActionId is null)
            {
                manual.Add(new RecipeStepResult(step.StepIndex, display++, step.ActionId, risk,
                    RecipeStepRunStatus.Pending, 0, false, "sem desfazer automático"));
                continue;
            }
            if (!await SameDeviceAsync(target, runId, null, progress, ct).ConfigureAwait(false))
            {
                return new RecipeRevertResult(runId, reverted, manual, null, "o aparelho mudou ou desapareceu");
            }

            try
            {
                var undoDefinition = _registry.Require(step.UndoActionId);
                var command = await BuildCommandAsync(step.UndoActionId, step.UndoParams,
                    artifacts ?? [], artifactResolver, ct).ConfigureAwait(false);
                var audit = new RecipeAuditContext(runId, start.RecipeId, start.RecipeVersion,
                    step.StepIndex, start.DeviceKey, step.UndoActionId);
                var result = await _exec.ExecuteAsync(target, command, 15000, ct,
                    recipe: audit).ConfigureAwait(false);
                var ok = IsSuccess(result);
                reverted.Add(new RecipeStepResult(step.StepIndex, display++, step.ActionId, risk,
                    ok ? RecipeStepRunStatus.Reverted : RecipeStepRunStatus.Failed, 1, true,
                    ok ? null : result.Output));
                if (ok)
                {
                    progress?.Report(new RecipeEvent(RecipeEventKind.StepReverted, runId,
                        step.StepIndex, step.StepIndex, step.ActionId, risk));
                }
                else
                {
                    return new RecipeRevertResult(runId, reverted, manual, null,
                        "falha ao desfazer " + step.ActionId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reverted.Add(new RecipeStepResult(step.StepIndex, display++, step.ActionId, risk,
                    RecipeStepRunStatus.Failed, 1, true, ex.Message));
                return new RecipeRevertResult(runId, reverted, manual, null, ex.Message);
            }
        }

        _journal.Finish(runId, start.RecipeId, start.RecipeVersion, start.DeviceKey, "reverted");
        return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey);
    }

    private async Task<RecipePlan> BuildPlanAsync(
        Recipe recipe,
        RecipeRunRequest request,
        PreparedRecipe prepared,
        CancellationToken ct)
    {
        var prechecks = await RunPrechecksAsync(recipe, request, prepared.Inputs, ct).ConfigureAwait(false);
        var steps = prepared.Steps.Select(r => new RecipePlanStep(
            r.ManifestIndex,
            r.DisplayIndex,
            r.Step.Action,
            _registry.Require(r.Step.Action).Risk,
            r.Step.Undo is not null,
            r.Step.LabelKey,
            r.Step.ExplainKey,
            r.Step.ConfirmKey,
            r.Item)).ToList();
        int? pnrDisplay = null;
        if (recipe.PointOfNoReturn.HasValue)
        {
            pnrDisplay = prepared.Steps
                .Where(s => s.ManifestIndex >= recipe.PointOfNoReturn.Value)
                .Select(s => (int?)s.DisplayIndex)
                .FirstOrDefault();
        }
        return new RecipePlan(recipe, prechecks, steps, pnrDisplay, recipe.EstimatedSeconds);
    }

    private async Task<IReadOnlyList<RecipePrecheckResult>> RunPrechecksAsync(
        Recipe recipe,
        RecipeRunRequest request,
        IReadOnlyDictionary<string, object?> inputs,
        CancellationToken ct)
    {
        var results = new List<RecipePrecheckResult>();
        for (var i = 0; i < recipe.Prechecks.Count; i++)
        {
            var precheck = recipe.Prechecks[i];
            try
            {
                var parameters = SubstituteParams(precheck.Params, inputs,
                    new Dictionary<string, string>(), null);
                var command = await BuildCommandAsync(precheck.Action, parameters, [], null, ct).ConfigureAwait(false);
                var result = await _exec.ExecuteAsync(request.TargetSerial, command, 10000, ct).ConfigureAwait(false);
                var ok = IsSuccess(result) && EvaluateExpectation(precheck.Expect, result.Output);
                var status = ok ? RecipePrecheckStatus.Ok
                    : precheck.Blocking ? RecipePrecheckStatus.Blocked : RecipePrecheckStatus.Warning;
                results.Add(new RecipePrecheckResult(i, precheck.Action, precheck.LabelKey, status,
                    result.Output ?? result.RejectReason ?? ""));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(new RecipePrecheckResult(i, precheck.Action, precheck.LabelKey,
                    precheck.Blocking ? RecipePrecheckStatus.Blocked : RecipePrecheckStatus.Warning, ex.Message));
            }
        }
        return results;
    }

    private async Task<StepOutcome> ExecuteStepWithRetriesAsync(
        Recipe recipe,
        RecipeRunRequest request,
        RuntimeStep runtime,
        DeviceCommand command,
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, string> captures,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        string runId,
        string deviceKey,
        DeviceCommand? undoCommand,
        CancellationToken ct)
    {
        var maxAttempts = runtime.Step.OnFail.Kind == RecipeOnFailKind.Retry
            ? 1 + runtime.Step.OnFail.Retries
            : 1;
        string? detail = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var auditUndo = undoCommand is null ? null : new DeviceAuditUndo(undoCommand.Id, undoCommand.AuditArguments);
            var audit = new RecipeAuditContext(runId, recipe.Id, recipe.Version,
                runtime.DisplayIndex, deviceKey, runtime.Step.Action);
            var result = await _exec.ExecuteAsync(request.TargetSerial, command,
                runtime.Step.TimeoutMs, ct, auditUndo, audit).ConfigureAwait(false);
            if (result.Cancelled) return new StepOutcome(false, true, attempt, detail, new Dictionary<string, string>());
            if (!IsSuccess(result))
            {
                detail = result.Output ?? result.RejectReason ?? "comando falhou";
                continue;
            }

            if (runtime.Step.Verify is not null)
            {
                try
                {
                    var verifyParams = SubstituteParams(runtime.Step.Verify.Params, inputs, captures, runtime.Item);
                    var verifyCommand = await BuildCommandAsync(runtime.Step.Verify.Action, verifyParams,
                        artifacts, request.ArtifactResolver, ct).ConfigureAwait(false);
                    var verifyResult = await _exec.ExecuteAsync(request.TargetSerial, verifyCommand,
                        Math.Min(runtime.Step.TimeoutMs, 15000), ct).ConfigureAwait(false);
                    if (verifyResult.Cancelled)
                        return new StepOutcome(false, true, attempt, detail, new Dictionary<string, string>());
                    if (!IsSuccess(verifyResult) || !EvaluateExpectation(runtime.Step.Verify.Expect, verifyResult.Output))
                    {
                        detail = "verificação falhou";
                        continue;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    detail = "verificação inválida: " + ex.Message;
                    continue;
                }
            }

            var captured = new Dictionary<string, string>(StringComparer.Ordinal);
            var captureFailed = false;
            var outputLines = (result.StandardOutput ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (var capture in runtime.Step.Captures)
            {
                if (capture.Value >= outputLines.Length)
                {
                    detail = "captura sem linha: " + capture.Key;
                    captureFailed = true;
                    break;
                }
                captured[capture.Key] = outputLines[capture.Value].Trim();
            }
            if (captureFailed) continue;
            return new StepOutcome(true, false, attempt, null, captured);
        }
        return new StepOutcome(false, false, maxAttempts, detail, new Dictionary<string, string>());
    }

    private async Task<RecipeRunResult> StopBeforeOrAfterPointAsync(
        Recipe recipe,
        RecipeRunRequest request,
        string runId,
        string deviceKey,
        RuntimeStep current,
        List<RecipeStepResult> results,
        List<ExecutedUndo> undoable,
        LicenseClaim claim,
        bool crossedPointOfNoReturn,
        IProgress<RecipeEvent>? progress)
    {
        if (!crossedPointOfNoReturn)
        {
            await SafeAbortAsync(claim, CancellationToken.None).ConfigureAwait(false);
            await AutoRevertAsync(recipe, request.TargetSerial, runId, deviceKey, undoable, results, progress).ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "reverted");
            return new RecipeRunResult(RecipeRunStatus.Cancelled, runId, results,
                "cancelado antes do ponto sem retorno; alterações reversíveis desfeitas");
        }

        _journal.Finish(runId, recipe, deviceKey, "interrupted");
        return new RecipeRunResult(RecipeRunStatus.Cancelled, runId, results,
            "cancelado depois do ponto sem retorno; não foi desfeito automaticamente",
            ManualRevertKey: recipe.Revert.ManualTextKey);
    }

    private async Task AutoRevertAsync(
        Recipe recipe,
        string target,
        string runId,
        string deviceKey,
        List<ExecutedUndo> undoable,
        List<RecipeStepResult> results,
        IProgress<RecipeEvent>? progress)
    {
        progress?.Report(new RecipeEvent(RecipeEventKind.RevertStarted, runId));
        foreach (var undo in undoable.AsEnumerable().Reverse())
        {
            var audit = new RecipeAuditContext(runId, recipe.Id, recipe.Version,
                undo.Runtime.DisplayIndex, deviceKey, undo.Runtime.Step.Action);
            var result = await _exec.ExecuteAsync(target, undo.Command, undo.Runtime.Step.TimeoutMs,
                CancellationToken.None, recipe: audit).ConfigureAwait(false);
            if (IsSuccess(result))
            {
                SetResult(results, undo.Runtime.DisplayIndex, RecipeStepRunStatus.Reverted, 1, true);
                _journal.Step(runId, recipe, undo.Runtime.DisplayIndex, undo.Runtime.Step.Action, "reverted");
                progress?.Report(new RecipeEvent(RecipeEventKind.StepReverted, runId,
                    undo.Runtime.ManifestIndex, undo.Runtime.DisplayIndex, undo.Runtime.Step.Action,
                    _registry.Require(undo.Runtime.Step.Action).Risk));
            }
        }
    }

    private async Task<bool> VerifyLastCompletedBeforeResumeAsync(
        Recipe recipe,
        RecipeRunRequest request,
        PreparedRecipe prepared,
        HashSet<int> completedIndexes,
        IReadOnlyDictionary<string, string> captures,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        string runId,
        string deviceKey,
        CancellationToken ct)
    {
        var last = prepared.Steps
            .Where(s => completedIndexes.Contains(s.DisplayIndex))
            .OrderByDescending(s => s.DisplayIndex)
            .FirstOrDefault();
        if (last?.Step.Verify is null) return true;
        try
        {
            var inputs = prepared.Inputs;
            var parameters = SubstituteParams(last.Step.Verify.Params, inputs, captures, last.Item);
            var command = await BuildCommandAsync(last.Step.Verify.Action, parameters,
                artifacts, request.ArtifactResolver, ct).ConfigureAwait(false);
            var result = await _exec.ExecuteAsync(request.TargetSerial, command, 10000, ct).ConfigureAwait(false);
            return IsSuccess(result) && EvaluateExpectation(last.Step.Verify.Expect, result.Output);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> SameDeviceAsync(
        string target,
        string runId,
        RuntimeStep? runtime,
        IProgress<RecipeEvent>? progress,
        CancellationToken ct)
    {
        string? present;
        try
        {
            present = await _probe.GetPresentTargetAsync(target, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch
        {
            present = null;
        }
        if (present == target) return true;
        progress?.Report(new RecipeEvent(RecipeEventKind.DeviceMismatch, runId,
            runtime?.ManifestIndex, runtime?.DisplayIndex, runtime?.Step.Action));
        return false;
    }

    private async Task<DeviceCommand> BuildCommandAsync(
        string actionId,
        IReadOnlyDictionary<string, JsonElement> parameters,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        IRecipeArtifactResolver? resolver,
        CancellationToken ct)
    {
        var definition = _registry.Require(actionId);
        var context = new RecipeActionContext(async (artifactId, resolveCt) =>
        {
            var entry = artifacts.FirstOrDefault(a => a.Id == artifactId);
            if (entry is null)
                throw new RecipeValidationException("artefacto não autorizado no claim: " + artifactId);
            if (resolver is null)
                throw new RecipeValidationException("não existe ArtifactStore para resolver " + artifactId);
            return await resolver.ResolveAsync(entry, resolveCt).ConfigureAwait(false);
        });
        return await definition.CreateAsync(parameters, context, ct).ConfigureAwait(false);
    }

    private PreparedRecipe Prepare(Recipe recipe, RecipeRunRequest request)
    {
        ValidateRequest(recipe, request);
        var inputs = NormalizeInputs(recipe, request.Inputs);
        var steps = ExpandSteps(recipe, inputs);
        return new PreparedRecipe(inputs, steps);
    }

    private static void ValidateRequest(Recipe recipe, RecipeRunRequest request)
    {
        if (!recipe.Platforms.Contains(request.Platform))
            throw new RecipeValidationException("a receita não suporta a plataforma " + request.Platform);
        var valid = request.Platform == RecipePlatform.Android
            ? DeviceValidation.IsValidAdbSerial(request.TargetSerial)
            : DeviceValidation.IsValidIosUdid(request.TargetSerial);
        if (!valid) throw new RecipeValidationException("alvo inválido");
        if (string.IsNullOrWhiteSpace(request.Model)) throw new RecipeValidationException("modelo em falta");
    }

    internal static IReadOnlyDictionary<string, object?> NormalizeInputs(
        Recipe recipe,
        IReadOnlyDictionary<string, object?> supplied)
    {
        var specs = recipe.Inputs.ToDictionary(i => i.Id, StringComparer.Ordinal);
        foreach (var key in supplied.Keys)
            if (!specs.ContainsKey(key)) throw new RecipeValidationException("input desconhecido: " + key);

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in recipe.Inputs)
        {
            var has = supplied.TryGetValue(spec.Id, out var raw);
            if (!has || raw is null)
            {
                if (spec.DefaultValue is not null) raw = spec.DefaultValue;
                else if (spec.Required) throw new RecipeValidationException("input obrigatório em falta: " + spec.Id);
                else continue;
            }
            raw = MaterializeJson(raw);
            result[spec.Id] = spec.Type switch
            {
                RecipeInputType.Text => ValidateTextInput(spec, raw),
                RecipeInputType.File => ValidateFileInput(spec, raw),
                RecipeInputType.Number => ValidateNumberInput(spec, raw),
                RecipeInputType.Choice => ValidateChoiceInput(spec, raw),
                _ => throw new RecipeValidationException("tipo de input desconhecido"),
            };
        }
        return result;
    }

    private static object ValidateTextInput(RecipeInput spec, object? raw)
    {
        if (raw is not string value || value.Length == 0 || value.Length > 1000)
            throw new RecipeValidationException("input de texto inválido: " + spec.Id);
        return value;
    }

    private static object ValidateFileInput(RecipeInput spec, object? raw)
    {
        if (raw is not string value || !DeviceValidation.IsValidLocalPath(value))
            throw new RecipeValidationException("input de ficheiro inválido: " + spec.Id);
        return value;
    }

    private static object ValidateNumberInput(RecipeInput spec, object? raw)
    {
        var value = raw switch
        {
            double d => d,
            int i => i,
            long l => l,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => double.NaN,
        };
        if (double.IsNaN(value) || (spec.Min.HasValue && value < spec.Min.Value) ||
            (spec.Max.HasValue && value > spec.Max.Value))
            throw new RecipeValidationException("input numérico inválido: " + spec.Id);
        return value;
    }

    private static object ValidateChoiceInput(RecipeInput spec, object? raw)
    {
        if (spec.Multiple)
        {
            var values = raw switch
            {
                IEnumerable<string> strings => strings.ToList(),
                string single => [single],
                _ => throw new RecipeValidationException("input de escolha múltipla inválido: " + spec.Id),
            };
            if (values.Count > 200 || values.Any(string.IsNullOrWhiteSpace))
                throw new RecipeValidationException("input de escolha múltipla inválido: " + spec.Id);
            if (spec.Choices.Count > 0 && values.Any(v => !spec.Choices.Contains(v, StringComparer.Ordinal)))
                throw new RecipeValidationException("escolha fora da lista: " + spec.Id);
            return values;
        }

        if (raw is not string value || value.Length == 0)
            throw new RecipeValidationException("input de escolha inválido: " + spec.Id);
        if (spec.Choices.Count > 0 && !spec.Choices.Contains(value, StringComparer.Ordinal))
            throw new RecipeValidationException("escolha fora da lista: " + spec.Id);
        return value;
    }

    private static object? MaterializeJson(object? raw)
    {
        if (raw is not JsonElement el) return raw;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt64(out var integer) ? integer : el.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => el.EnumerateArray().Select(x => x.GetString() ?? "").ToList(),
            JsonValueKind.Null => null,
            _ => raw,
        };
    }

    private static List<RuntimeStep> ExpandSteps(Recipe recipe, IReadOnlyDictionary<string, object?> inputs)
    {
        var result = new List<RuntimeStep>();
        for (var manifestIndex = 0; manifestIndex < recipe.Steps.Count; manifestIndex++)
        {
            var step = recipe.Steps[manifestIndex];
            if (step.When is not null && step.When.IsInput &&
                !EvaluateCondition(step.When, inputs, new Dictionary<string, string>()))
                continue;

            if (step.ForeachInput is null)
            {
                result.Add(new RuntimeStep(manifestIndex, result.Count, step, null));
                continue;
            }

            if (!inputs.TryGetValue(step.ForeachInput, out var value) || value is not IEnumerable<string> values)
                throw new RecipeValidationException("foreach sem lista de entrada: " + step.ForeachInput);
            foreach (var item in values)
                result.Add(new RuntimeStep(manifestIndex, result.Count, step, item));
        }
        if (result.Count == 0) throw new RecipeValidationException("a receita não tem passos aplicáveis");
        return result;
    }

    private static bool EvaluateCondition(
        RecipeCondition condition,
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, string> captures)
    {
        string? actual = null;
        if (condition.IsInput && inputs.TryGetValue(condition.Name, out var input))
            actual = InputToString(input);
        else if (condition.IsCapture)
            captures.TryGetValue(condition.Name, out actual);
        return string.Equals(actual, condition.EqualsValue, StringComparison.Ordinal);
    }

    private static IReadOnlyDictionary<string, JsonElement> SubstituteParams(
        IReadOnlyDictionary<string, JsonElement> parameters,
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, string> captures,
        string? item)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var kv in parameters)
        {
            if (kv.Value.ValueKind != JsonValueKind.String)
            {
                result[kv.Key] = kv.Value;
                continue;
            }
            var text = kv.Value.GetString()!;
            if (item is not null) text = text.Replace("{item}", item, StringComparison.Ordinal);
            text = InputToken.Replace(text, match =>
                inputs.TryGetValue(match.Groups[1].Value, out var input)
                    ? InputToString(input) ?? ""
                    : match.Value);
            text = CaptureToken.Replace(text, match =>
                captures.TryGetValue(match.Groups[1].Value, out var capture)
                    ? capture
                    : match.Value);
            result[kv.Key] = JsonSerializer.SerializeToElement(text);
        }
        return result;
    }

    private static string? InputToString(object? input) => input switch
    {
        null => null,
        string s => s,
        IEnumerable<string> values => string.Join(',', values),
        double d => d.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        _ => input.ToString(),
    };

    private static bool EvaluateExpectation(RecipeExpectation? expect, string? output)
    {
        if (expect is null) return true;
        output ??= "";
        return expect.Kind switch
        {
            RecipeExpectationKind.Equals => string.Equals(output.Trim(), expect.Value ?? "", StringComparison.Ordinal),
            RecipeExpectationKind.Contains => output.Contains(expect.Value ?? "", StringComparison.Ordinal),
            RecipeExpectationKind.NumberEquals => ExtractNumber(output) == expect.Number,
            RecipeExpectationKind.NumberAtLeast => ExtractNumber(output) >= expect.Number,
            RecipeExpectationKind.NumberAtMost => ExtractNumber(output) <= expect.Number,
            _ => false,
        };
    }

    private static double ExtractNumber(string output)
    {
        var match = NumberInOutput.Match(output);
        return match.Success && double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : double.NaN;
    }

    private static bool IsSuccess(DeviceExecResult result) =>
        result.Started && result.ExitOk && !result.TimedOut && !result.Cancelled && !result.Rejected;

    private static List<RecipeStepResult> PendingResults(IReadOnlyList<RuntimeStep> steps) => steps.Select(s =>
    {
        var risk = RecipeActionRegistry.Default.Require(s.Step.Action).Risk;
        return new RecipeStepResult(s.ManifestIndex, s.DisplayIndex, s.Step.Action, risk,
            RecipeStepRunStatus.Pending, 0, s.Step.Undo is not null);
    }).ToList();

    private static void SetResult(
        List<RecipeStepResult> results,
        int displayIndex,
        RecipeStepRunStatus status,
        int attempts,
        bool canUndo,
        string? detail = null)
    {
        var index = results.FindIndex(r => r.DisplayIndex == displayIndex);
        if (index < 0) return;
        var old = results[index];
        results[index] = old with { Status = status, Attempts = attempts, CanUndo = canUndo, Detail = detail };
    }

    private async Task SafeAbortAsync(LicenseClaim claim, CancellationToken ct)
    {
        try { await _licenseGate.AbortAsync(claim, ct).ConfigureAwait(false); }
        catch { }
    }

    private sealed record RuntimeStep(int ManifestIndex, int DisplayIndex, RecipeStep Step, string? Item);

    private sealed record PreparedRecipe(
        IReadOnlyDictionary<string, object?> Inputs,
        IReadOnlyList<RuntimeStep> Steps);

    private sealed record ExecutedUndo(RuntimeStep Runtime, DeviceCommand Command);

    private sealed record StepOutcome(
        bool Success,
        bool Cancelled,
        int Attempts,
        string? Detail,
        IReadOnlyDictionary<string, string> Captures);

    private sealed class AdbRecipeDeviceProbe(DeviceExec exec) : IRecipeDeviceProbe
    {
        public async Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default)
        {
            var result = await exec.ExecuteAsync(AdbCommands.ListDevices(), 5000, ct).ConfigureAwait(false);
            if (!IsSuccess(result)) return null;
            foreach (var line in (result.StandardOutput ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] == expectedTarget && parts[1] == "device")
                    return expectedTarget;
            }
            return null;
        }
    }
}
