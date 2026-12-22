using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using OficinaDiag.Recipes.Ui;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Correções da ronda de review do PR-Agent (PR7): teto do orçamento do scan,
/// tags de build combinadas, repetição de receita só sem escrita concluída,
/// e contexto de suporte preservado no corte de 200k.
/// </summary>
public sealed class ReviewFixesTests
{
    // ── orçamento do scan cobre o pior caso inteiro ─────────────────────

    [Fact]
    public void TetoComBugreportCobreDuasTentativasMaisORestoDoScan()
    {
        // Um teto mais curto cortava a segunda tentativa a meio: o operador
        // via «tempo limite» sem o teto anunciado ter sido respeitado.
        Assert.Equal(2 * AndroidCollector.BugreportTimeoutMs + AndroidCollector.ScanBudgetMs,
            AndroidCollector.ScanWithBugreportBudgetMs);
    }

    // ── tags de build combinadas ────────────────────────────────────────

    [Theory]
    [InlineData("release-keys", "compilação de produção")]
    [InlineData("test-keys", "compilação de teste")]
    [InlineData("release-keys,test-keys", "compilação com chaves de teste")]
    [InlineData("test-keys,release-keys", "compilação com chaves de teste")]
    [InlineData("release-keys,dev-keys", "compilação com chaves de desenvolvimento")]
    [InlineData("release-keys,outra-coisa", "compilação de produção")]
    [InlineData("valor,inventado", "desconhecida")]
    public void TagsDeBuildCombinadasNaoCaemNaReserva(string cru, string esperado)
    {
        Assert.Equal(esperado, DeviceValueText.Simple("security.build", cru));
    }

    // ── repetição de receita: nunca por cima de escrita concluída ───────

    private static RecipeStepResult Passo(DeviceRisk risco, RecipeStepRunStatus estado) =>
        new(0, 0, "acao", risco, estado, 1, false);

    private static RecipeRunResult Resultado(string? erro, params RecipeStepResult[] passos) =>
        new(RecipeRunStatus.Failed, "run", passos, erro);

    [Fact]
    public void Retentativa_InvalidoAntesDeEscreverSemNenhumaEscrita_Oferece()
    {
        var resultado = Resultado("passo inválido antes de escrever: url inválida",
            Passo(DeviceRisk.Leitura, RecipeStepRunStatus.Ok),
            Passo(DeviceRisk.Destrutivo, RecipeStepRunStatus.Failed));
        Assert.True(RecipeRunViewModel.CanOfferRetry(resultado, "recipe.error.generic"));
    }

    [Fact]
    public void Retentativa_InvalidoAntesDeEscreverComEscritaAnterior_NuncaOferece()
    {
        // O passo que falhou não escreveu — mas um passo de escrita ANTERIOR
        // concluiu. Repetir a receita inteira por cima dele é o cenário
        // proibido, mesmo com erro de validação.
        var resultado = Resultado("passo inválido antes de escrever: url inválida",
            Passo(DeviceRisk.Destrutivo, RecipeStepRunStatus.Ok),
            Passo(DeviceRisk.Destrutivo, RecipeStepRunStatus.Failed));
        Assert.False(RecipeRunViewModel.CanOfferRetry(resultado, "recipe.error.generic"));
    }

    [Fact]
    public void Retentativa_EscritaComAvisoTambemEEvidencia()
    {
        var resultado = Resultado("passo inválido antes de escrever: x",
            Passo(DeviceRisk.Reversivel, RecipeStepRunStatus.Warning));
        Assert.False(RecipeRunViewModel.CanOfferRetry(resultado, "recipe.error.generic"));
    }

    [Fact]
    public void Retentativa_CatalogoInvalido_NuncaOferece()
    {
        var resultado = Resultado(null);
        Assert.False(RecipeRunViewModel.CanOfferRetry(resultado, "recipe.error.catalog"));
    }

    // ── contexto de suporte preservado no corte de 200k ─────────────────

    [Fact]
    public void CorteDoLogComOrcamentoMenorPreservaOCabecalho()
    {
        // O orçamento descontado do cabeçalho é o que garante que o contexto
        // do erro sobrevive: o registo é cortado a ele, não depois dele.
        var logGrande = new string('x', 250_000);
        var orcamento = IntakeRules.LogMaxChars - 500;
        var preparado = IntakeRules.PrepareLogForUpload(logGrande, orcamento);
        Assert.NotNull(preparado);
        Assert.True(preparado!.Length <= orcamento,
            $"preparado com {preparado.Length} chars acima do orçamento {orcamento}");
    }

    [Fact]
    public void CorteDoLogSemOrcamentoMantemComportamentoAntigo()
    {
        var logPequeno = "linhas pequenas";
        Assert.Equal(logPequeno, IntakeRules.PrepareLogForUpload(logPequeno));
        Assert.Null(IntakeRules.PrepareLogForUpload(""));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public void CorteDoLogComOrcamentoZeroOuNegativoDevolveNullSemExcecao(int maxChars)
    {
        Assert.Null(IntakeRules.PrepareLogForUpload("erro qualquer", maxChars));
    }

    [Fact]
    public void CorteDoLogComOrcamentoMenorQueOMarcadorNaoRebenta()
    {
        var preparado = IntakeRules.PrepareLogForUpload("abcdefghijklmnopqrstuvwxyz", 5);
        Assert.NotNull(preparado);
        Assert.Equal("vwxyz", preparado);
    }
}
