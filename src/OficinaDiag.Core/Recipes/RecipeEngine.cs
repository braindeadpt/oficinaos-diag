using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
        // O lock é por APARELHO: a device key inclui o produto, e duas receitas
        // diferentes no mesmo telemóvel não se podem intercalar em escritas.
        using var deviceLock = await _journal.AcquireDeviceLockAsync(
            RecipeDeviceKey.Compute("device-lock", request.TargetSerial, request.Model), ct).ConfigureAwait(false);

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
            if (journalStart is null || journalStart.RecipeId != recipe.Id ||
                journalStart.RecipeVersion != recipe.Version || journalStart.DeviceKey != deviceKey ||
                _journal.GetTerminalStatus(request.ResumeRunId!) is not null)
            {
                return new RecipeRunResult(RecipeRunStatus.Failed, request.ResumeRunId!, [], "retoma inválida");
            }
            if (request.Inputs.Count == 0 && journalStart.Inputs.Count > 0)
            {
                // Inputs sensíveis nunca estão no journal (vão redigidos): ressuscitá-los
                // usava o literal «[redacted]» como valor real — em falta é a verdade.
                var sensitiveIds = recipe.Inputs.Where(i => i.Sensitive).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
                effectiveRequest = request with
                {
                    Inputs = journalStart.Inputs
                        .Where(kv => !sensitiveIds.Contains(kv.Key))
                        .ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal),
                };
            }
        }

        var prepared = Prepare(recipe, effectiveRequest);
        var planFingerprint = ComputePlanFingerprint(recipe, prepared);
        if (resuming && journalStart!.PlanFingerprint != planFingerprint)
        {
            return new RecipeRunResult(RecipeRunStatus.Failed, request.ResumeRunId!, [],
                "o plano da retoma não é o plano original; inicie uma execução nova");
        }

        var runId = resuming ? request.ResumeRunId! : Guid.NewGuid().ToString("N");
        var plan = await BuildPlanAsync(recipe, effectiveRequest, prepared, ct).ConfigureAwait(false);
        progress?.Report(new RecipeEvent(RecipeEventKind.PlanReady, runId));
        if (plan.Blocked)
        {
            return new RecipeRunResult(RecipeRunStatus.Failed, runId,
                PendingResults(prepared.Steps), "pré-verificação bloqueante falhou");
        }

        if (!resuming)
        {
            var journaledInputs = prepared.Inputs.ToDictionary(
                kv => kv.Key,
                kv => recipe.Inputs.FirstOrDefault(i => i.Id == kv.Key)?.Sensitive == true
                    ? (object?)"[redacted]"
                    : kv.Value,
                StringComparer.Ordinal);
            _journal.Start(runId, recipe, deviceKey, journaledInputs, planFingerprint);
        }

        LicenseClaim claim;
        try
        {
            claim = await _licenseGate.ClaimAsync(recipe, deviceKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Numa retoma o run já tem escritas concluídas: terminar como aborted
            // deitava fora a reconciliação. Fica incompleto para nova tentativa.
            if (!resuming)
                _journal.Finish(runId, recipe, deviceKey, "aborted");
            return new RecipeRunResult(RecipeRunStatus.Failed, runId,
                PendingResults(prepared.Steps), "claim falhou: " + ex.Message);
        }

        var results = PendingResults(prepared.Steps).ToList();
        var journalSteps = resuming ? _journal.GetSteps(runId) : [];
        var stepStates = LatestStepStates(journalSteps);
        var completedIndexes = stepStates.Values
            .Where(s => s.Status is "ok" or "warning" or "skipped")
            .Select(s => s.StepIndex)
            .ToHashSet();
        var uncertainIndexes = stepStates.Values
            .Where(s => s.Status is "started" or "failed" or "revert-failed")
            .Select(s => s.StepIndex)
            .ToHashSet();
        var captures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in stepStates.Values.OrderBy(s => s.StepIndex))
        {
            if (step.Status is not ("ok" or "warning")) continue;
            foreach (var capture in step.Captures)
                captures[capture.Key] = capture.Value;
        }

        var crossedPointOfNoReturn = resuming && HasCrossedPointOfNoReturn(recipe, prepared, runId);

        async Task AbortIfBeforePointAsync()
        {
            if (!HasCrossedPointOfNoReturn(recipe, prepared, runId))
                await SafeAbortAsync(claim, CancellationToken.None).ConfigureAwait(false);
        }

        if (resuming && _journal.HasMarker(runId, "rollback"))
        {
            // A recuperação já começou: reabrir o forward loop reexecutava passos
            // que o rollback acabou de desfazer. O caminho a seguir é o Desfazer.
            await AbortIfBeforePointAsync().ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "a reversão desta execução já começou; use o Desfazer para terminar a recuperação",
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        if (resuming && uncertainIndexes.Count > 0)
        {
            await AbortIfBeforePointAsync().ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "há um passo anterior com resultado incerto; reveja ou desfaça antes de continuar",
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        if (resuming && !await SameDeviceAsync(request.TargetSerial, runId, null, progress, ct).ConfigureAwait(false))
        {
            await AbortIfBeforePointAsync().ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "o aparelho mudou ou desapareceu antes da retoma");
        }
        if (resuming && !await VerifyCompletedBeforeResumeAsync(
                recipe, effectiveRequest, prepared, stepStates, completedIndexes, claim.Artifacts, ct).ConfigureAwait(false))
        {
            await AbortIfBeforePointAsync().ConfigureAwait(false);
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "a verificação dos passos já concluídos falhou na retoma",
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        var sawWarning = stepStates.Values.Any(s => s.Status == "warning");

        foreach (var runtime in prepared.Steps)
        {
            var resultIndex = runtime.DisplayIndex;
            if (completedIndexes.Contains(runtime.DisplayIndex))
            {
                var priorStatus = stepStates.TryGetValue(runtime.DisplayIndex, out var prior) && prior.Status == "warning"
                    ? RecipeStepRunStatus.Warning
                    : RecipeStepRunStatus.Skipped;
                SetResult(results, resultIndex, priorStatus, 0, runtime.Step.Undo is not null, "já concluído");
                continue;
            }

            if (!await SameDeviceAsync(request.TargetSerial, runId, runtime, progress, ct).ConfigureAwait(false))
            {
                await AbortIfBeforePointAsync().ConfigureAwait(false);
                _journal.Finish(runId, recipe, deviceKey, "interrupted");
                return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                    "o aparelho mudou ou desapareceu", ManualRevertKey: recipe.Revert.ManualTextKey);
            }
            if (ct.IsCancellationRequested)
            {
                return await StopBeforeOrAfterPointAsync(
                    recipe, effectiveRequest, runId, deviceKey, results, claim,
                    crossedPointOfNoReturn || HasCrossedPointOfNoReturn(recipe, prepared, runId), progress).ConfigureAwait(false);
            }

            if (runtime.Step.When.Any(c => c.IsCapture && !EvaluateCondition(c, prepared.Inputs, captures)))
            {
                SetResult(results, resultIndex, RecipeStepRunStatus.Skipped, 0, runtime.Step.Undo is not null, "condição não cumprida");
                _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "skipped");
                continue;
            }

            foreach (var requiredCapture in runtime.Step.RequiresCaptures)
            {
                if (!captures.ContainsKey(requiredCapture))
                {
                    await AbortIfBeforePointAsync().ConfigureAwait(false);
                    SetResult(results, resultIndex, RecipeStepRunStatus.Failed, 0, runtime.Step.Undo is not null,
                        "captura em falta: " + requiredCapture);
                    _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "failed");
                    _journal.Finish(runId, recipe, deviceKey, "interrupted");
                    return new RecipeRunResult(RecipeRunStatus.Failed, runId, results,
                        "captura em falta: " + requiredCapture, ManualRevertKey: recipe.Revert.ManualTextKey);
                }
            }

            var definition = _registry.Require(runtime.Step.Action);
            DeviceCommand? command = null;
            DeviceCommand? undoCommand = null;
            IReadOnlyDictionary<string, JsonElement>? undoParams = null;
            IReadOnlyDictionary<string, JsonElement>? substitutedParams = null;
            RecipeActionContext? actionContext = null;
            try
            {
                substitutedParams = SubstituteParams(runtime.Step.Params, prepared.Inputs, captures, runtime.Item);
                actionContext = CreateActionContext(recipe, effectiveRequest, claim.Artifacts,
                    runId, deviceKey, runtime, confirmer);
                if (!definition.IsComposite)
                    command = await BuildCommandAsync(runtime.Step.Action, substitutedParams,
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
                await AbortIfBeforePointAsync().ConfigureAwait(false);
                SetResult(results, resultIndex, RecipeStepRunStatus.Failed, 0, runtime.Step.Undo is not null, ex.Message);
                _journal.Finish(runId, recipe, deviceKey, "interrupted");
                return new RecipeRunResult(RecipeRunStatus.Failed, runId, results,
                    "passo inválido antes de escrever: " + ex.Message, ManualRevertKey: recipe.Revert.ManualTextKey);
            }

            var compositeConfirmsItself = definition is CompositeRecipeActionDefinition { HandlesOwnConfirmation: true };
            if (!compositeConfirmsItself &&
                (runtime.Step.ConfirmKey is not null || definition.Risk == DeviceRisk.Destrutivo))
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
                        undoCommand is not null, runtime.Item), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    confirmed = false;
                }
                if (!confirmed)
                {
                    return await StopBeforeOrAfterPointAsync(
                        recipe, effectiveRequest, runId, deviceKey, results, claim,
                        crossedPointOfNoReturn || HasCrossedPointOfNoReturn(recipe, prepared, runId), progress).ConfigureAwait(false);
                }
            }

            if (recipe.PointOfNoReturn.HasValue && runtime.ManifestIndex >= recipe.PointOfNoReturn.Value)
                _journal.MarkPointOfNoReturn(runId);

            progress?.Report(new RecipeEvent(RecipeEventKind.StepStarted, runId,
                runtime.ManifestIndex, runtime.DisplayIndex, runtime.Step.Action, definition.Risk));

            // O estado started é deliberadamente anterior à escrita. Se o processo
            // morrer aqui, a retoma trata o passo como incerto em vez de repetir
            // uma escrita que pode já ter sido aplicada.
            _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "started",
                runtime.Step.Undo?.Action, undoParams);

            var outcome = await ExecuteStepWithRetriesAsync(
                recipe, effectiveRequest, runtime, command, definition, substitutedParams!, actionContext!,
                prepared.Inputs, captures, claim.Artifacts,
                runId, deviceKey, undoCommand, ct).ConfigureAwait(false);

            if (outcome.Cancelled)
            {
                // Cancelado antes de arrancar: o write-ahead «started» mentiria
                // para a recuperação — sem esta correção a retoma tratava como
                // incerto e o desfazer corria para uma escrita que nunca existiu.
                if (outcome.NotLaunched)
                    _journal.Step(runId, recipe, runtime.DisplayIndex, runtime.Step.Action, "not-launched",
                        runtime.Step.Undo?.Action, undoParams);
                return await StopBeforeOrAfterPointAsync(
                    recipe, effectiveRequest, runId, deviceKey, results, claim,
                    crossedPointOfNoReturn || HasCrossedPointOfNoReturn(recipe, prepared, runId), progress).ConfigureAwait(false);
            }

            if (outcome.Success)
            {
                foreach (var capture in outcome.Captures) captures[capture.Key] = capture.Value;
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

            await AbortIfBeforePointAsync().ConfigureAwait(false);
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

        if (completionError is not null)
        {
            // Não marcar como completed: a execução no aparelho terminou, mas a
            // liquidação da licença ainda precisa de retoma/reconciliação.
            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Failed, runId, results, completionError,
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        var status = sawWarning ? RecipeRunStatus.CompletedWithWarnings : RecipeRunStatus.Completed;
        _journal.Finish(runId, recipe, deviceKey,
            sawWarning ? "completed-with-warnings" : "completed");
        progress?.Report(new RecipeEvent(RecipeEventKind.RunFinished, runId));
        return new RecipeRunResult(status, runId, results,
            ManualRevertKey: recipe.Revert.ManualTextKey);
    }

    /// <summary>
    /// Desfaz em ordem inversa usando os desfazer gravados no journal. O serial
    /// não é persistido por privacidade; target + modelo têm de reproduzir a
    /// mesma DeviceKey antes de qualquer escrita, o que impede desfazer no aparelho errado.
    /// </summary>
    public async Task<RecipeRevertResult> RevertAsync(
        string runId,
        string target,
        string model,
        IReadOnlyList<RecipeArtifactEntry>? artifacts = null,
        IRecipeArtifactResolver? artifactResolver = null,
        IProgress<RecipeEvent>? progress = null,
        CancellationToken ct = default)
    {
        var start = _journal.GetStart(runId);
        if (start is null) return new RecipeRevertResult(runId, [], [], null, "runId desconhecido");
        if (string.IsNullOrWhiteSpace(model))
            return new RecipeRevertResult(runId, [], [], start.ManualRevertKey, "modelo em falta");
        if (!DeviceValidation.IsValidAdbSerial(target) && !DeviceValidation.IsValidIosUdid(target))
            return new RecipeRevertResult(runId, [], [], start.ManualRevertKey, "alvo inválido");

        var productKey = start.Product ?? start.RecipeId;
        var deviceKey = RecipeDeviceKey.Compute(productKey, target, model);
        if (!string.Equals(deviceKey, start.DeviceKey, StringComparison.Ordinal))
        {
            return new RecipeRevertResult(runId, [], [], start.ManualRevertKey,
                "o aparelho ligado não é o aparelho desta execução");
        }

        using var deviceLock = await _journal.AcquireDeviceLockAsync(
            RecipeDeviceKey.Compute("device-lock", target, model), ct).ConfigureAwait(false);
        if (_journal.GetTerminalStatus(runId) == "reverted")
            return new RecipeRevertResult(runId, [], [], start.ManualRevertKey, "execução já revertida");

        var stepStates = LatestStepStates(_journal.GetSteps(runId));
        var journalSteps = stepStates.Values
            .Where(s => s.Status is "ok" or "warning" or "started" or "failed" or "revert-failed")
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
                return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey,
                    "o aparelho mudou ou desapareceu");
            }

            try
            {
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
                    _journal.Step(runId, start.RecipeId, start.RecipeVersion, step.StepIndex,
                        step.ActionId, "reverted", step.UndoActionId, step.UndoParams);
                    progress?.Report(new RecipeEvent(RecipeEventKind.StepReverted, runId,
                        step.StepIndex, step.StepIndex, step.ActionId, risk));
                }
                else
                {
                    _journal.Step(runId, start.RecipeId, start.RecipeVersion, step.StepIndex,
                        step.ActionId, "revert-failed", step.UndoActionId, step.UndoParams);
                    return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey,
                        "falha ao desfazer " + step.ActionId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _journal.Step(runId, start.RecipeId, start.RecipeVersion, step.StepIndex,
                    step.ActionId, "revert-failed", step.UndoActionId, step.UndoParams);
                reverted.Add(new RecipeStepResult(step.StepIndex, display++, step.ActionId, risk,
                    RecipeStepRunStatus.Failed, 1, true, ex.Message));
                return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey, ex.Message);
            }
        }

        if (manual.Count == 0)
        {
            _journal.Finish(runId, start.RecipeId, start.RecipeVersion, start.DeviceKey, "reverted");
            return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey);
        }

        return new RecipeRevertResult(runId, reverted, manual, start.ManualRevertKey,
            "há passos sem desfazer automático; a execução não foi marcada como revertida");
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
        DeviceCommand? command,
        RecipeActionDefinition definition,
        IReadOnlyDictionary<string, JsonElement> actionParams,
        RecipeActionContext actionContext,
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
            DeviceExecResult result;
            if (definition.IsComposite)
            {
                result = await definition.ExecuteCompositeAsync(request.TargetSerial,
                    actionParams, actionContext, ct).ConfigureAwait(false);
            }
            else
            {
                result = await _exec.ExecuteAsync(request.TargetSerial, command!,
                    runtime.Step.TimeoutMs, ct, auditUndo, audit).ConfigureAwait(false);
            }
            if (result.Cancelled)
                // Só a primeira tentativa cancelada antes de arrancar prova que nada
                // aconteceu: chegar à tentativa N>1 significa que a N-1 correu no aparelho.
                return new StepOutcome(false, true, attempt, detail, new Dictionary<string, string>(),
                    NotLaunched: !result.Started && attempt == 1);
            if (!IsSuccess(result))
            {
                detail = result.Output ?? result.RejectReason ?? "comando falhou";
                // O ADB pode terminar sem stdout e escrever o motivo apenas no stderr.
                // Preservar só a categoria, nunca o texto que pode incluir o número de série.
                if (recipe.Product == "coruja" && string.IsNullOrWhiteSpace(detail))
                {
                    if (result.StandardError.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
                        detail = "unauthorized";
                    else if (result.StandardError.Contains("device offline", StringComparison.OrdinalIgnoreCase)
                        || result.StandardError.Contains("no devices", StringComparison.OrdinalIgnoreCase)
                        || (result.StandardError.Contains("device", StringComparison.OrdinalIgnoreCase)
                            && result.StandardError.Contains("not found", StringComparison.OrdinalIgnoreCase)))
                        detail = "device not found";
                }
                continue;
            }

            // O expect do passo olha para o stdout da PRÓPRIA ação — comandos
            // como `pm clear` saem com código 0 e stdout vazio na falha, por
            // isso o sucesso exige a confirmação textual declarada.
            if (runtime.Step.Expect is not null &&
                !EvaluateExpectation(runtime.Step.Expect, result.StandardOutput ?? ""))
            {
                detail = "saída sem a confirmação esperada";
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
                string? value = null;
                if (capture.Value.Line is { } line)
                {
                    if (line < outputLines.Length)
                        value = outputLines[line].Trim();
                }
                else if (capture.Value.Contains is { } needle)
                {
                    value = outputLines
                        .Where(l => l.Contains(needle, StringComparison.Ordinal))
                        .Select(l => l.Trim())
                        .FirstOrDefault();
                }
                if (value is null)
                {
                    detail = "captura sem linha: " + capture.Key;
                    captureFailed = true;
                    break;
                }
                captured[capture.Key] = value;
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
        List<RecipeStepResult> results,
        LicenseClaim claim,
        bool crossedPointOfNoReturn,
        IProgress<RecipeEvent>? progress)
    {
        if (!crossedPointOfNoReturn)
        {
            await SafeAbortAsync(claim, CancellationToken.None).ConfigureAwait(false);
            var recovery = await AutoRevertJournalAsync(
                recipe, request.TargetSerial, runId, deviceKey, results,
                claim.Artifacts, request.ArtifactResolver, progress).ConfigureAwait(false);
            if (recovery.Complete)
            {
                _journal.Finish(runId, recipe, deviceKey, "reverted");
                return new RecipeRunResult(RecipeRunStatus.Cancelled, runId, results,
                    "cancelado antes do ponto sem retorno; alterações reversíveis desfeitas");
            }

            _journal.Finish(runId, recipe, deviceKey, "interrupted");
            return new RecipeRunResult(RecipeRunStatus.Interrupted, runId, results,
                "cancelado antes do ponto sem retorno, mas a reversão ficou incompleta ou incerta",
                ManualRevertKey: recipe.Revert.ManualTextKey);
        }

        _journal.Finish(runId, recipe, deviceKey, "interrupted");
        return new RecipeRunResult(RecipeRunStatus.Cancelled, runId, results,
            "cancelado depois do ponto sem retorno; não foi desfeito automaticamente",
            ManualRevertKey: recipe.Revert.ManualTextKey);
    }

    /// <summary>
    /// Desfaz apenas passos confirmados como ok e já gravados no journal. Passos
    /// started/failed/warning são incertos para rollback automático: ficam como
    /// evidência e exigem decisão manual em vez de uma escrita cega.
    /// </summary>
    private async Task<AutoRevertOutcome> AutoRevertJournalAsync(
        Recipe recipe,
        string target,
        string runId,
        string deviceKey,
        List<RecipeStepResult> results,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        IRecipeArtifactResolver? artifactResolver,
        IProgress<RecipeEvent>? progress)
    {
        progress?.Report(new RecipeEvent(RecipeEventKind.RevertStarted, runId));
        _journal.MarkRollbackStarted(runId);
        var states = LatestStepStates(_journal.GetSteps(runId));
        var failed = false;
        var manual = false;
        var uncertain = states.Values.Any(s =>
            (s.Status is "started" or "failed" or "revert-failed" or "warning") &&
            _registry.Require(s.ActionId).Risk != DeviceRisk.Leitura);

        foreach (var step in states.Values
                     .Where(s => s.Status == "ok")
                     .OrderByDescending(s => s.StepIndex))
        {
            var risk = _registry.Require(step.ActionId).Risk;
            if (risk == DeviceRisk.Leitura) continue;
            if (step.UndoActionId is null)
            {
                manual = true;
                SetResult(results, step.StepIndex, RecipeStepRunStatus.Pending, 0, false,
                    "sem desfazer automático");
                continue;
            }

            try
            {
                var command = await BuildCommandAsync(step.UndoActionId, step.UndoParams,
                    artifacts, artifactResolver, CancellationToken.None).ConfigureAwait(false);
                var audit = new RecipeAuditContext(runId, recipe.Id, recipe.Version,
                    step.StepIndex, deviceKey, step.UndoActionId);
                var result = await _exec.ExecuteAsync(target, command, 15000,
                    CancellationToken.None, recipe: audit).ConfigureAwait(false);
                if (IsSuccess(result))
                {
                    SetResult(results, step.StepIndex, RecipeStepRunStatus.Reverted, 1, true);
                    _journal.Step(runId, recipe, step.StepIndex, step.ActionId, "reverted",
                        step.UndoActionId, step.UndoParams);
                    progress?.Report(new RecipeEvent(RecipeEventKind.StepReverted, runId,
                        step.StepIndex, step.StepIndex, step.ActionId, risk));
                }
                else
                {
                    failed = true;
                    SetResult(results, step.StepIndex, RecipeStepRunStatus.Failed, 1, true,
                        result.Output ?? "falha ao desfazer");
                    _journal.Step(runId, recipe, step.StepIndex, step.ActionId, "revert-failed",
                        step.UndoActionId, step.UndoParams);
                    break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
                SetResult(results, step.StepIndex, RecipeStepRunStatus.Failed, 1, true, ex.Message);
                _journal.Step(runId, recipe, step.StepIndex, step.ActionId, "revert-failed",
                    step.UndoActionId, step.UndoParams);
                break;
            }
        }

        return new AutoRevertOutcome(!failed && !manual && !uncertain, failed, manual, uncertain);
    }

    private static IReadOnlyDictionary<int, RecipeJournalStep> LatestStepStates(
        IEnumerable<RecipeJournalStep> journalSteps)
    {
        var result = new Dictionary<int, RecipeJournalStep>();
        foreach (var step in journalSteps)
            result[step.StepIndex] = step;
        return result;
    }

    /// <summary>
    /// A travessia é o marcador duradouro, gravado depois da confirmação e
    /// antes do primeiro dispatch na fronteira. Um passo skipped na fronteira
    /// nunca atravessa (não executou), e o simples «próximo passo do plano»
    /// também não: nada foi escrito ainda.
    /// </summary>
    /// <summary>
    /// Atravessar o ponto sem retorno é ter EVIDÊNCIA de execução na/depois da
    /// fronteira: um passo started/ok/warning/failed. A confirmação aprovada por
    /// si só não atravessa — um cancelamento antes do arranque (not-launched)
    /// prova que nada irreversível aconteceu, e um passo skipped nunca executou.
    /// O journal é a fonte tanto na execução viva como na retoma: a write-ahead
    /// de cada passo já lá está antes do arranque.
    /// </summary>
    private bool HasCrossedPointOfNoReturn(Recipe recipe, PreparedRecipe prepared, string runId)
    {
        if (!recipe.PointOfNoReturn.HasValue) return false;
        var point = recipe.PointOfNoReturn.Value;
        var states = LatestStepStates(_journal.GetSteps(runId));
        return prepared.Steps.Any(step => step.ManifestIndex >= point
            && states.TryGetValue(step.DisplayIndex, out var journaled)
            && journaled.Status is "started" or "ok" or "warning" or "failed" or "reverted" or "revert-failed");
    }

    private static string ComputePlanFingerprint(Recipe recipe, PreparedRecipe prepared)
    {
        var payload = new
        {
            recipe.Id,
            recipe.Version,
            Inputs = prepared.Inputs.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key,
                    kv => recipe.Inputs.FirstOrDefault(i => i.Id == kv.Key)?.Sensitive == true
                        ? "[redacted]"
                        : kv.Value,
                    StringComparer.Ordinal),
            recipe.PointOfNoReturn,
            Steps = prepared.Steps.Select(step => new
            {
                step.ManifestIndex,
                step.DisplayIndex,
                step.Step.Action,
                step.Item,
                step.Step.ConfirmKey,
                OnFail = step.Step.OnFail.Kind.ToString(),
                When = step.Step.When.Select(c => c.ToString()).ToList(),
                step.Step.RequiresCaptures,
                step.Step.ForeachInput,
                Expect = step.Step.Expect?.ToString(),
                Captures = step.Step.Captures.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.Ordinal),
                Verify = step.Step.Verify is null ? null : new
                {
                    step.Step.Verify.Action,
                    step.Step.Verify.Expect,
                    Params = step.Step.Verify.Params.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                },
                Undo = step.Step.Undo is null ? null : new
                {
                    step.Step.Undo.Action,
                    Params = step.Step.Undo.Params.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                },
                Params = step.Step.Params.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            }).ToList(),
        };
        var json = JsonSerializer.Serialize(payload);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    /// <summary>
    /// Retoma não confia só no journal: todos os passos concluídos que têm
    /// verificação declarativa são relidos, com os inputs/capturas do plano
    /// original. Se algum estado já não está no aparelho, a execução fica
    /// interrompida para decisão em vez de escrever por cima dessa mudança.
    /// </summary>
    private async Task<bool> VerifyCompletedBeforeResumeAsync(
        Recipe recipe,
        RecipeRunRequest request,
        PreparedRecipe prepared,
        IReadOnlyDictionary<int, RecipeJournalStep> stepStates,
        HashSet<int> completedIndexes,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        CancellationToken ct)
    {
        // Primeira passagem: capturas na ordem original + a chave de verificação
        // de cada passo. Passos que escrevem na mesma chave têm a mesma ação de
        // verificação com os mesmos parâmetros — só o último é relevante, porque
        // um passo posterior pode ter sobrescrito o valor de propósito.
        var captures = new Dictionary<string, string>(StringComparer.Ordinal);
        var verifiable = new List<(int Index, string Key, RuntimeStep Runtime,
            IReadOnlyDictionary<string, JsonElement> Params)>();
        foreach (var runtime in prepared.Steps.OrderBy(s => s.DisplayIndex))
        {
            if (!completedIndexes.Contains(runtime.DisplayIndex)) continue;
            var skipVerify = false;
            if (stepStates.TryGetValue(runtime.DisplayIndex, out var journaled))
            {
                foreach (var capture in journaled.Captures)
                    captures[capture.Key] = capture.Value;
                // Um passo skipped nunca escreveu — verificar o valor que teria
                // escrito bloqueava a retoma contra o estado correto do aparelho.
                skipVerify = journaled.Status == "skipped";
            }
            if (runtime.Step.Verify is null || skipVerify) continue;
            try
            {
                var parameters = SubstituteParams(runtime.Step.Verify.Params, prepared.Inputs, captures, runtime.Item);
                var key = runtime.Step.Verify.Action + "" + string.Join("",
                    parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => kv.Key + "=" + kv.Value.ToString()));
                verifiable.Add((runtime.DisplayIndex, key, runtime, parameters));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return false;
            }
        }

        // Segunda passagem: dentro de cada grupo só a ESCRITA mais recente substitui
        // as anteriores. Uma verificação de leitura não prova substituição de estado —
        // mantém-se independente mesmo partilhando a consulta com escritas.
        var effective = verifiable
            .GroupBy(v => v.Key)
            .SelectMany(g =>
            {
                var writes = g.Where(v =>
                    _registry.Require(v.Runtime.Step.Action).Risk != Devices.Exec.DeviceRisk.Leitura).ToList();
                var porVerificar = g.Where(v =>
                    _registry.Require(v.Runtime.Step.Action).Risk == Devices.Exec.DeviceRisk.Leitura).ToList();
                if (writes.Count > 0)
                    porVerificar.Add(writes.OrderBy(v => v.Index).Last());
                return porVerificar;
            });
        foreach (var (_, _, runtime, parameters) in effective.OrderBy(v => v.Index))
        {
            try
            {
                var command = await BuildCommandAsync(runtime.Step.Verify!.Action, parameters,
                    artifacts, request.ArtifactResolver, ct).ConfigureAwait(false);
                var result = await _exec.ExecuteAsync(request.TargetSerial, command, 10000, ct).ConfigureAwait(false);
                if (!IsSuccess(result) || !EvaluateExpectation(runtime.Step.Verify.Expect, result.Output))
                    return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return false;
            }
        }
        return true;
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

    private RecipeActionContext CreateActionContext(
        Recipe recipe,
        RecipeRunRequest request,
        IReadOnlyList<RecipeArtifactEntry> artifacts,
        string runId,
        string deviceKey,
        RuntimeStep runtime,
        IRecipeConfirmer confirmer)
    {
        return new RecipeActionContext(async (artifactId, resolveCt) =>
        {
            var entry = artifacts.FirstOrDefault(a => a.Id == artifactId);
            if (entry is null)
                throw new RecipeValidationException("artefacto não autorizado no claim: " + artifactId);
            if (request.ArtifactResolver is null)
                throw new RecipeValidationException("não existe ArtifactStore para resolver " + artifactId);
            return await request.ArtifactResolver.ResolveAsync(entry, resolveCt).ConfigureAwait(false);
        })
        {
            ExecuteCommand = (command, timeoutMs, token) =>
            {
                var audit = new RecipeAuditContext(runId, recipe.Id, recipe.Version,
                    runtime.DisplayIndex, deviceKey, runtime.Step.Action);
                return _exec.ExecuteAsync(request.TargetSerial, command, timeoutMs, token, recipe: audit);
            },
            Confirmer = confirmer,
            RunId = runId,
            Recipe = recipe,
            StepIndex = runtime.ManifestIndex,
            ActionId = runtime.Step.Action,
        };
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
        ValidateInputTemplatesResolvable(steps, inputs);
        return new PreparedRecipe(inputs, steps);
    }

    /// <summary>
    /// Um `{input:…}` sem valor só falhava a meio da execução, depois de
    /// passos já escritos. Templates de input são todos conhecíveis no plano
    /// — os de captura é que não, esses dependem do aparelho.
    /// </summary>
    private static void ValidateInputTemplatesResolvable(
        IReadOnlyList<RuntimeStep> steps, IReadOnlyDictionary<string, object?> inputs)
    {
        foreach (var step in steps)
        {
            foreach (var kv in step.Step.Params)
            {
                if (kv.Value.ValueKind != JsonValueKind.String) continue;
                foreach (Match match in InputToken.Matches(kv.Value.GetString()!))
                {
                    var name = match.Groups[1].Value;
                    if (!inputs.TryGetValue(name, out var value) || value is null)
                        throw new RecipeValidationException(
                            $"passo {step.ManifestIndex}: template «{{input:{name}}}» sem valor — falta o input");
                }
            }
        }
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
                RecipeInputType.Boolean => ValidateBooleanInput(spec, raw),
                _ => throw new RecipeValidationException("tipo de input desconhecido"),
            };
        }
        return result;
    }

    private static object ValidateBooleanInput(RecipeInput spec, object? raw)
    {
        var value = raw switch
        {
            bool b => b,
            string s when s is "true" or "false" => s == "true",
            _ => (bool?)null,
        };
        return value ?? throw new RecipeValidationException("input booleano inválido: " + spec.Id);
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
        if (!double.IsFinite(value) || (spec.Min.HasValue && value < spec.Min.Value) ||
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
            if (step.When.Any(c => c.IsInput && !EvaluateCondition(c, inputs, new Dictionary<string, string>())))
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
        if (condition.Exists)
            return condition.IsCapture && captures.ContainsKey(condition.Name);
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
            RecipeExpectationKind.NoAccountsDetected => OficinaDiag.Install.CorujaInstallPrechecks.ParseAccountsCount(output) is not > 0,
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

    private sealed record AutoRevertOutcome(bool Complete, bool Failed, bool Manual, bool Uncertain);

    private sealed record StepOutcome(
        bool Success,
        bool Cancelled,
        int Attempts,
        string? Detail,
        IReadOnlyDictionary<string, string> Captures,
        bool NotLaunched = false);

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
