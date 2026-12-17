using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Prova o motor sem adb nem telefone: o runner falso é uma pequena máquina de
/// estado Android, o journal é ficheiro temporário e o probe decide quando o
/// aparelho desaparece. Os testes visam as garantias de segurança, não o stdout.
/// </summary>
public sealed class RecipeEngineTests
{
    private const string Serial = "SERIALTESTE1";
    private const string Model = "PixelTeste";

    [Fact]
    public async Task PassoDestrutivoSemConfirmacao_NaoCorreEDesfazEmOrdemInversa()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsDestructiveManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => false));

        Assert.Equal(RecipeRunStatus.Cancelled, result.Status);
        Assert.DoesNotContain(h.Calls, c => c.Contains("pm uninstall", StringComparison.Ordinal));
        var writes = h.Calls.Where(c => c.Contains("settings put", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, writes.Count);
        Assert.EndsWith("window_animation_scale 0", writes[0]);
        Assert.EndsWith("transition_animation_scale 0", writes[1]);
        Assert.EndsWith("transition_animation_scale 1", writes[2]);
        Assert.EndsWith("window_animation_scale 1", writes[3]);
        Assert.Contains("abort", h.Gate.Events);
    }

    [Fact]
    public async Task CancelamentoAntesDoPontoSemRetorno_ReverteAutomaticamente()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        var verifiedFirst = false;
        h.OnCall = line =>
        {
            if (!verifiedFirst && line.Contains("settings get", StringComparison.Ordinal)
                && line.EndsWith("window_animation_scale", StringComparison.Ordinal))
            {
                verifiedFirst = true;
                cts.Cancel();
            }
        };
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true), ct: cts.Token);

        Assert.Equal(RecipeRunStatus.Cancelled, result.Status);
        var writes = h.Calls.Where(c => c.Contains("settings put", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, writes.Count);
        Assert.EndsWith("window_animation_scale 0", writes[0]);
        Assert.EndsWith("window_animation_scale 1", writes[1]);
        Assert.Equal("1", h.Settings["window_animation_scale"]);
        Assert.Contains("abort", h.Gate.Events);
    }

    [Fact]
    public async Task ClaimFalhado_NaoDeixaCorrerNadaDepoisDoPontoSemRetorno()
    {
        using var h = new Harness();
        h.Gate.ThrowOnClaim = true;
        var recipe = RecipeLoader.Load(TwoSettingsDestructiveManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Failed, result.Status);
        Assert.DoesNotContain(h.Calls, c => c.Contains("pm uninstall", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Calls, c => c.Contains("settings put", StringComparison.Ordinal));
        Assert.DoesNotContain("complete", h.Gate.Events);
    }

    [Fact]
    public async Task AparelhoTrocadoAMeio_ParaERetomaPeloJournalQuandoOMesmoVolta()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);
        Assert.Equal(1, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
        Assert.NotNull(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));

        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Completed, resumed.Status);
        Assert.Equal(interrupted.RunId, resumed.RunId);
        var writes = h.Calls.Where(c => c.Contains("settings put", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, writes.Count);
        Assert.EndsWith("window_animation_scale 0", writes[0]);
        Assert.EndsWith("transition_animation_scale 0", writes[1]);
        Assert.Null(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));
    }

    [Fact]
    public async Task RetomaComEstadoConcluidoAlterado_ParaAntesDeEscreverPorCima()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);
        h.Settings["window_animation_scale"] = "9";

        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Interrupted, resumed.Status);
        Assert.Contains("verificação dos passos já concluídos", resumed.Error);
        Assert.Equal(1, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
        Assert.NotNull(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));
    }

    [Fact]
    public async Task ClaimEDescomplete_TemOrdemCertaEmVoltaDaVerificacaoFinal()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsDestructiveManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Completed, result.Status);
        var claim = h.Order.IndexOf("claim");
        var uninstall = h.Order.IndexOf("uninstall");
        var verify = h.Order.IndexOf("verify-final");
        var complete = h.Order.IndexOf("complete");
        Assert.True(claim >= 0 && uninstall > claim && verify > uninstall && complete > verify,
            string.Join(",", h.Order));
    }

    [Fact]
    public async Task PassosAuditados_TemRunRecipeVersaoIndiceDeviceKeyEUndo()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.True(result.Success);
        Assert.Equal(2, h.AuditEntries.Count);
        var first = h.AuditEntries[0];
        Assert.Equal(result.RunId, first.Recipe!.RunId);
        Assert.Equal(recipe.Id, first.Recipe.RecipeId);
        Assert.Equal(recipe.Version, first.Recipe.RecipeVersion);
        Assert.Equal(0, first.Recipe.StepIndex);
        Assert.Equal(h.DeviceKey, first.Recipe.DeviceKey);
        Assert.Equal("android.settings.put", first.Recipe.StepAction);
        Assert.Equal("android.settings.put", first.Undo!.CommandId);
        Assert.Equal("1", first.Undo.Arguments["value"]);
        Assert.Equal(64, first.Recipe.DeviceKey.Length);
        Assert.DoesNotContain(Serial, first.Recipe.DeviceKey, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RevertAsync_DesfazPassosConcluidosEmOrdemInversa()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsManifest);
        var run = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.True(run.Success);
        h.Calls.Clear();

        var revert = await h.Engine.RevertAsync(run.RunId, Serial, Model);

        Assert.True(revert.Success, revert.Error);
        var writes = h.Calls.Where(c => c.Contains("settings put", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, writes.Count);
        Assert.EndsWith("transition_animation_scale 1", writes[0]);
        Assert.EndsWith("window_animation_scale 1", writes[1]);
        Assert.Equal(2, revert.Reverted.Count);
        Assert.Empty(revert.ManualSteps);
    }

    [Fact]
    public async Task RevertAsync_ComAparelhoErrado_NaoEscreveNada()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsManifest);
        var run = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.True(run.Success);
        h.Calls.Clear();

        var revert = await h.Engine.RevertAsync(run.RunId, "SERIALTESTE2", Model);

        Assert.False(revert.Success);
        Assert.Contains("não é o aparelho", revert.Error);
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task RetomaExplicitaDeRunTerminal_ERecusada()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsManifest);
        var run = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.True(run.Success);
        var writesBefore = h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal));

        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = run.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Failed, resumed.Status);
        Assert.Contains("retoma inválida", resumed.Error);
        Assert.Equal(writesBefore, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RetomaComInputsDiferentes_ERecusadaPeloPlano()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(InputSettingsManifest);
        var request = h.Request with
        {
            Inputs = new Dictionary<string, object?> { ["valor"] = "0" },
        };

        var interrupted = await h.Engine.RunAsync(recipe, request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);

        h.Probe.AlwaysPresent = true;
        var wrongInputs = await h.Engine.RunAsync(recipe,
            request with { ResumeRunId = interrupted.RunId, Inputs = new Dictionary<string, object?> { ["valor"] = "1" } },
            new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Failed, wrongInputs.Status);
        Assert.Contains("plano da retoma", wrongInputs.Error);
        Assert.Equal(1, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));

        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Completed, resumed.Status);
        Assert.Equal(2, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RetomaComPassoStartedSemConclusao_EIncertaENaoRepeteEscrita()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);
        h.Journal.Step(interrupted.RunId, recipe, 1, "android.settings.put", "started",
            "android.settings.put");

        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Interrupted, resumed.Status);
        Assert.Contains("resultado incerto", resumed.Error);
        Assert.Equal(1, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task FalhaNumUndoAutomatico_NaoFechaRunComoRevertidoERetomaSoEsseUndo()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        var verifiedFirst = false;
        h.FailUndoPuts = true;
        h.OnCall = line =>
        {
            if (!verifiedFirst && line.Contains("settings get", StringComparison.Ordinal)
                && line.EndsWith("window_animation_scale", StringComparison.Ordinal))
            {
                verifiedFirst = true;
                cts.Cancel();
            }
        };
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var cancelled = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true), ct: cts.Token);

        Assert.Equal(RecipeRunStatus.Interrupted, cancelled.Status);
        Assert.NotNull(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));
        Assert.Equal("0", h.Settings["window_animation_scale"]);

        h.FailUndoPuts = false;
        var revert = await h.Engine.RevertAsync(cancelled.RunId, Serial, Model);

        Assert.True(revert.Success, revert.Error);
        Assert.Equal("1", h.Settings["window_animation_scale"]);
        Assert.Null(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));
        var undoWrites = h.Calls.Where(c => c.Contains("settings put", StringComparison.Ordinal)
            && c.EndsWith("window_animation_scale 1", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, undoWrites.Count); // uma falha automática + uma retoma manual, nunca replay duplo
    }

    [Fact]
    public async Task CompleteFalhado_DeixaRunRecuperavelEOProximoResumeSoLiquida()
    {
        using var h = new Harness();
        h.Gate.ThrowOnComplete = true;
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var failed = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Failed, failed.Status);
        Assert.Contains("complete falhou", failed.Error);
        Assert.NotNull(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));

        h.Gate.ThrowOnComplete = false;
        var writesBefore = h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal));
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = failed.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Completed, resumed.Status);
        Assert.Equal(writesBefore, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)));
        Assert.Equal(2, h.Gate.Events.Count(e => e == "claim"));
        Assert.Equal(1, h.Gate.Events.Count(e => e == "complete"));
    }

    [Fact]
    public async Task RetomaDepoisDeWarning_PreservaCompletedWithWarningsEEstadoDoPasso()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(WarnThenSettingsManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);

        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.CompletedWithWarnings, resumed.Status);
        Assert.Equal(RecipeStepRunStatus.Warning, resumed.Steps[0].Status);
        Assert.Equal(RecipeStepRunStatus.Ok, resumed.Steps[1].Status);
    }

    [Fact]
    public async Task InputDesconhecido_ERecusadoAntesDeQualquerEscrita()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load(TwoSettingsManifest);
        var request = h.Request with
        {
            Inputs = new Dictionary<string, object?> { ["desconhecido"] = "x" },
        };

        await Assert.ThrowsAsync<RecipeValidationException>(() =>
            h.Engine.RunAsync(recipe, request, new Confirmer(_ => true)));
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task RetomaComClaimFalhado_FicaIncompletaParaNovaTentativa()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);

        h.Probe.AlwaysPresent = true;
        h.Gate.ThrowOnClaim = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Failed, resumed.Status);
        Assert.Contains("claim falhou", resumed.Error);
        // Não ficou aborted: a reconciliação das escritas já feitas continua possível.
        Assert.NotNull(h.Journal.FindIncomplete(recipe.Id, h.DeviceKey));
    }

    [Fact]
    public async Task RetomaDepoisDeRollbackIniciado_ERecusadaSemReabrirOForward()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        var verifiedFirst = false;
        h.FailUndoPuts = true;
        h.OnCall = line =>
        {
            if (!verifiedFirst && line.Contains("settings get", StringComparison.Ordinal)
                && line.EndsWith("window_animation_scale", StringComparison.Ordinal))
            {
                verifiedFirst = true;
                cts.Cancel();
            }
        };
        var recipe = RecipeLoader.Load(TwoSettingsManifest);

        var cancelled = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true), ct: cts.Token);
        Assert.Equal(RecipeRunStatus.Interrupted, cancelled.Status);

        h.FailUndoPuts = false;
        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = cancelled.RunId }, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Interrupted, resumed.Status);
        Assert.Contains("usa o Desfazer", resumed.Error);
        // Nenhuma escrita forward nova: o passo desfeito não pode reexecutar neste caminho.
        Assert.Equal(1, h.Calls.Count(c => c.Contains("settings put", StringComparison.Ordinal)
            && c.EndsWith("window_animation_scale 0", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CancelamentoAntesDeArrancar_GravaNotLaunchedEmVezDeIncerto()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        var recipe = RecipeLoader.Load(ConfirmSecondStepManifest);
        var confirmer = new Confirmer(_ =>
        {
            cts.Cancel();
            return true;
        });

        var result = await h.Engine.RunAsync(recipe, h.Request, confirmer, ct: cts.Token);

        Assert.Equal(RecipeRunStatus.Cancelled, result.Status);
        var steps = h.Journal.GetSteps(result.RunId)
            .Where(step => step.StepIndex == 1).ToList();
        Assert.Equal("not-launched", steps[^1].Status);
        // O passo reversível foi desfeito; o que nunca arrancou não gerou undo nenhum.
        Assert.Equal("1", h.Settings["window_animation_scale"]);
        Assert.Equal(0, h.Calls.Count(c => c.Contains("transition_animation_scale", StringComparison.Ordinal)
            && c.Contains("put", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task VerificacaoSobreescritaPorPassoPosterior_NaoBloqueiaRetoma()
    {
        using var h = new Harness();
        h.Gate.ThrowOnComplete = true;
        var recipe = RecipeLoader.Load(SameKeyTwiceManifest);

        var failed = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Failed, failed.Status);
        Assert.Equal("1", h.Settings["window_animation_scale"]);

        h.Gate.ThrowOnComplete = false;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = failed.RunId }, new Confirmer(_ => true));

        // O passo 1 verificava 0, mas o passo 2 escreveu 1 de propósito: só o estado
        // efetivo interessa e a retoma liquida sem reler a pós-condição substituída.
        Assert.Equal(RecipeRunStatus.Completed, resumed.Status);
    }

    [Fact]
    public async Task ConfirmacaoRecusadaNaRetoma_DesfazPorqueNadaNaFronteiraExecutou()
    {
        using var h = new Harness();
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(true);
        h.Probe.Responses.Enqueue(false);
        var recipe = RecipeLoader.Load(TwoSettingsDestructiveManifest);

        var interrupted = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Interrupted, interrupted.Status);

        h.Probe.AlwaysPresent = true;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = interrupted.RunId }, new Confirmer(_ => false));

        // O uninstall nunca arrancou: sem marcador de travessia a recusa na fronteira
        // desfaz as escritas reversíveis como numa execução nova.
        Assert.Equal(RecipeRunStatus.Cancelled, resumed.Status);
        Assert.Equal("1", h.Settings["window_animation_scale"]);
        Assert.Equal("1", h.Settings["transition_animation_scale"]);
        Assert.Equal(0, h.Calls.Count(c => c.Contains("pm uninstall", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CancelamentoAntesDoArranqueNaFronteira_DesfazComoRecusa()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        var recipe = RecipeLoader.Load(TwoSettingsDestructiveManifest);
        var confirmer = new Confirmer(_ =>
        {
            cts.Cancel();
            return true;
        });

        var result = await h.Engine.RunAsync(recipe, h.Request, confirmer, ct: cts.Token);

        // aprovado mas nunca arrancado: nada irreversível aconteceu — o cancelamento
        // desfaz as escritas reversíveis como uma recusa na confirmação
        Assert.Equal(RecipeRunStatus.Cancelled, result.Status);
        Assert.Equal("1", h.Settings["window_animation_scale"]);
        Assert.Equal("1", h.Settings["transition_animation_scale"]);
        Assert.Equal(0, h.Calls.Count(c => c.Contains("pm uninstall", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task VerificacaoDeLeitura_NaoSubstituiAPosCondicaoDaEscrita()
    {
        using var h = new Harness();
        h.Gate.ThrowOnComplete = true;
        var recipe = RecipeLoader.Load(WriteThenReadSameKeyManifest);

        var failed = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));
        Assert.Equal(RecipeRunStatus.Failed, failed.Status);

        // o aparelho perde o valor que a escrita instalou
        h.Settings["window_animation_scale"] = "9";
        h.Gate.ThrowOnComplete = false;
        var resumed = await h.Engine.RunAsync(recipe,
            h.Request with { ResumeRunId = failed.RunId }, new Confirmer(_ => true));

        // a verificação de leitura (numberAtLeast 0) passaria com qualquer valor;
        // é a pós-condição da escrita que manda — a retoma tem de parar
        Assert.Equal(RecipeRunStatus.Interrupted, resumed.Status);
        Assert.Contains("verificação dos passos já concluídos", resumed.Error);
    }

    private const string WriteThenReadSameKeyManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.writeread",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" },
          "label": "maint.act.animoff",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.get",
          "params": { "namespace": "global", "key": "window_animation_scale" },
          "label": "maint.snap.uptime",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "numberAtLeast", "value": 0 }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string ConfirmSecondStepManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.confirmsecond",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "0" },
          "label": "maint.act.animoff",
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "transition_animation_scale", "value": "0" },
          "label": "maint.act.animrestore",
          "confirmKey": "maint.confirm",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": ["maint.confirm"],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string SameKeyTwiceManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.samekey",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "0" },
          "label": "maint.act.animoff",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" },
          "label": "maint.act.animrestore",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string WarnThenSettingsManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.warnresume",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "warn_scale", "value": "0" },
          "label": "maint.act.animoff",
          "onFail": "warn",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "transition_animation_scale", "value": "0" },
          "label": "maint.act.animrestore",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "transition_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "transition_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string InputSettingsManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.input",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        {
          "id": "valor",
          "type": "text",
          "required": true,
          "label": "maint.apps"
        }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "{input:valor}" },
          "label": "maint.act.animoff",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "transition_animation_scale", "value": "0" },
          "label": "maint.act.animrestore",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "transition_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "transition_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string TwoSettingsManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.settings",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "0" },
          "label": "maint.act.animoff",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "transition_animation_scale", "value": "0" },
          "label": "maint.act.animrestore",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "transition_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "transition_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private const string TwoSettingsDestructiveManifest = """
    {
      "schemaVersion": 1,
      "id": "test.engine.destructive",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "0" },
          "label": "maint.act.animoff",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "window_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "window_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "transition_animation_scale", "value": "0" },
          "label": "maint.act.animrestore",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "transition_animation_scale" },
            "expect": { "op": "equals", "value": "0" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "transition_animation_scale", "value": "1" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.uninstall",
          "params": { "package": "com.exemplo.app", "keepData": true },
          "label": "maint.act.clearcache",
          "confirmKey": "maint.confirm",
          "verify": {
            "action": "android.dumpsys.package",
            "params": { "package": "com.exemplo.app" },
            "expect": { "op": "equals", "value": "" }
          },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": ["maint.confirm"],
      "pointOfNoReturn": 2,
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private sealed class Harness : IDisposable
    {
        private readonly DirectoryInfo _dir;

        public Harness()
        {
            _dir = Directory.CreateTempSubdirectory("oficinadiag-recipe-engine-");
            var adb = Path.Combine(_dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            Journal = new RecipeRunJournal(Path.Combine(_dir.FullName, "recipe-runs.jsonl"));
            Probe = new Probe();
            Gate = new Gate(Order);
            Exec = new DeviceExec(adb, new Sink(AuditEntries), Runner);
            Engine = new RecipeEngine(Exec, Gate, Journal, Probe);
            Settings["window_animation_scale"] = "1";
            Settings["transition_animation_scale"] = "1";
            Request = new RecipeRunRequest
            {
                TargetSerial = Serial,
                Model = Model,
                Platform = RecipePlatform.Android,
            };
            DeviceKey = RecipeDeviceKey.Compute("test.engine.settings", Serial, Model);
        }

        public DeviceExec Exec { get; }
        public RecipeEngine Engine { get; }
        public RecipeRunJournal Journal { get; }
        public Probe Probe { get; }
        public Gate Gate { get; }
        public RecipeRunRequest Request { get; }
        public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);
        public List<string> Calls { get; } = [];
        public List<string> Order { get; } = [];
        public List<DeviceAuditEntry> AuditEntries { get; } = [];
        public Action<string>? OnCall { get; set; }
        public bool FailUndoPuts { get; set; }
        public string DeviceKey { get; }

        private ToolProcessResult Runner(string exe, IReadOnlyList<string> args, int timeoutMs,
            CancellationToken ct, System.Text.Encoding? encoding)
        {
            var line = string.Join(' ', args);
            Calls.Add(line);
            OnCall?.Invoke(line);
            string stdout = "";
            if (line.Contains("settings get", StringComparison.Ordinal))
            {
                stdout = Settings.GetValueOrDefault(args[^1], "");
            }
            else if (line.Contains("settings put", StringComparison.Ordinal))
            {
                if (FailUndoPuts && args[^1] == "1")
                    return new ToolProcessResult("", "undo falhou", 1, false, false, true);
                if (args[^2] == "warn_scale")
                    return new ToolProcessResult("", "warn falhou", 1, false, false, true);
                Settings[args[^2]] = args[^1];
            }
            else if (line.Contains("pm uninstall", StringComparison.Ordinal))
            {
                stdout = "Success";
                Order.Add("uninstall");
            }
            else if (line.Contains("dumpsys package", StringComparison.Ordinal))
            {
                Order.Add("verify-final");
            }
            else if (line.Contains("getprop", StringComparison.Ordinal))
            {
                stdout = "28";
            }
            return new ToolProcessResult(stdout, "", 0, false, false, true);
        }

        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }

    private sealed class Probe : IRecipeDeviceProbe
    {
        public Queue<bool> Responses { get; } = new();
        public bool AlwaysPresent { get; set; }

        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default)
        {
            var present = AlwaysPresent || (Responses.Count > 0 ? Responses.Dequeue() : true);
            return Task.FromResult(present ? expectedTarget : null);
        }
    }

    private sealed class Gate(List<string> order) : ILicenseGate
    {
        public List<string> Events { get; } = [];
        public bool ThrowOnClaim { get; set; }
        public bool ThrowOnComplete { get; set; }

        public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default)
        {
            Events.Add("claim");
            order.Add("claim");
            if (ThrowOnClaim) throw new InvalidOperationException("sem créditos");
            return Task.FromResult(new LicenseClaim("install-teste", null, []));
        }

        public Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default)
        {
            if (ThrowOnComplete) throw new InvalidOperationException("falha de rede na liquidação");
            Events.Add("complete");
            order.Add("complete");
            return Task.CompletedTask;
        }

        public Task AbortAsync(LicenseClaim claim, CancellationToken ct = default)
        {
            Events.Add("abort");
            order.Add("abort");
            return Task.CompletedTask;
        }
    }

    private sealed class Confirmer(Func<RecipeConfirmationRequest, bool> confirm) : IRecipeConfirmer
    {
        public Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default) =>
            Task.FromResult(confirm(request));
    }

    private sealed class Sink(List<DeviceAuditEntry> entries) : IDeviceAuditSink
    {
        public void Write(DeviceAuditEntry entry) => entries.Add(entry);
    }
}
