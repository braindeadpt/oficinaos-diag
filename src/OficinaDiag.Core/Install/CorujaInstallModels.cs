using OficinaDiag.Recipes;

namespace OficinaDiag.Install;

public sealed record CorujaInstallClaim(
    LicenseClaim License,
    DateTimeOffset ExpiresAt,
    bool Free,
    string? ShopToken,
    string? Voucher);

public sealed record CloudInstallClaimResult(
    bool Ok,
    CorujaInstallClaim? Claim,
    string? ErrorCode,
    int StatusCode,
    string Message);

public sealed record CloudInstallOperationResult(
    bool Ok,
    string? ErrorCode,
    int StatusCode,
    string Message);

public sealed record CorujaCompletionPayload(string InstalledVersion, object? Compat);

public enum CorujaProofOutcome
{
    Funcionou,
    NaoFuncionou,
    NaoTestei,
}

public sealed record CorujaProofAnswer(CorujaProofOutcome Outcome, string? Motivo);

public static class CorujaCompat
{
    public static readonly IReadOnlyList<string> ProofIds =
        ["ligar_favorito", "receber_chamada", "ver_foto", "pedir_ajuda"];

    public static readonly IReadOnlyList<string> Motivos =
    [
        "chamada_nao_saiu",
        "nao_tocou",
        "foto_nao_apareceu",
        "home_abriu_outro_launcher",
        "app_nao_abriu",
        "home_nao_voltou",
        "outro",
    ];

    /// <summary>
    /// A validação do «Experimente agora» mora no Core para ser testável sem
    /// WPF: nenhuma prova vem pré-marcada e concluir exige resposta explícita
    /// em todas — «Não testei» conta como resposta, mas tem de ser escolhido.
    /// «Não funcionou» exige um motivo da lista fixa, também ele escolhido.
    /// </summary>
    public static bool ProvaCompleta(CorujaProofAnswer? answer)
    {
        if (answer is null) return false;
        if (answer.Outcome != CorujaProofOutcome.NaoFuncionou) return true;
        return !string.IsNullOrWhiteSpace(answer.Motivo)
            && Motivos.Contains(answer.Motivo, StringComparer.Ordinal);
    }

    public static bool ProvasCompletas(IReadOnlyDictionary<string, CorujaProofAnswer?> provas) =>
        ProofIds.All(id => provas.TryGetValue(id, out var answer) && ProvaCompleta(answer));

    public static object BuildPayload(
        string fabricante,
        string modelo,
        string? nomeComercial,
        int sdk,
        string versaoApp,
        string versaoDiag,
        int? ramMb,
        IReadOnlyDictionary<string, string> verificacoes,
        IReadOnlyDictionary<string, CorujaProofAnswer> provas)
    {
        var confirmacao = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (proof, answer) in provas)
        {
            var row = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["resultado"] = answer.Outcome switch
                {
                    CorujaProofOutcome.Funcionou => "funcionou",
                    CorujaProofOutcome.NaoFuncionou => "nao_funcionou",
                    _ => "nao_testei",
                },
            };
            if (answer.Outcome == CorujaProofOutcome.NaoFuncionou &&
                !string.IsNullOrWhiteSpace(answer.Motivo) && Motivos.Contains(answer.Motivo, StringComparer.Ordinal))
                row["motivo"] = answer.Motivo;
            confirmacao[proof] = row;
        }

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["produto"] = "coruja",
            ["fabricante"] = fabricante,
            ["modelo"] = modelo,
            ["sdk"] = sdk,
            ["versaoApp"] = versaoApp,
            ["versaoDiag"] = versaoDiag,
            ["verificacoes"] = verificacoes.ToDictionary(kv => kv.Key, kv => (object)kv.Value, StringComparer.Ordinal),
            ["confirmacao"] = confirmacao,
        };
        if (!string.IsNullOrWhiteSpace(nomeComercial)) payload["nomeComercial"] = nomeComercial;
        if (ramMb.HasValue) payload["ramMb"] = ramMb.Value;
        return payload;
    }
}

public sealed class PreclaimedLicenseGate : ILicenseGate
{
    private readonly LicenseClaim _claim;
    private readonly Func<CancellationToken, Task<CorujaCompletionPayload>> _collectCompletion;
    private readonly Func<CorujaCompletionPayload, CancellationToken, Task> _complete;
    private readonly Func<CancellationToken, Task> _abort;
    private readonly Recipe _expectedRecipe;
    private readonly string _expectedDeviceKey;
    private bool _claimed;
    private bool _completed;
    private bool _aborted;

    public PreclaimedLicenseGate(
        LicenseClaim claim,
        Func<CancellationToken, Task<CorujaCompletionPayload>> collectCompletion,
        Func<CorujaCompletionPayload, CancellationToken, Task> complete,
        Func<CancellationToken, Task> abort,
        Recipe? expectedRecipe = null,
        string? expectedDeviceKey = null)
    {
        _claim = claim;
        _expectedRecipe = expectedRecipe ?? throw new ArgumentNullException(nameof(expectedRecipe));
        _expectedDeviceKey = expectedDeviceKey ?? throw new ArgumentNullException(nameof(expectedDeviceKey));
        _collectCompletion = collectCompletion;
        _complete = complete;
        _abort = abort;
    }

    public bool Claimed => _claimed;
    public bool Completed => _completed;
    public bool Aborted => _aborted;

    public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default)
    {
        if (_claimed) throw new RecipeValidationException("esta licença já foi usada numa execução");
        if (!ReferenceEquals(recipe, _expectedRecipe) ||
            recipe.Id != _expectedRecipe.Id || recipe.Version != _expectedRecipe.Version ||
            recipe.Product != _expectedRecipe.Product || deviceKey != _expectedDeviceKey)
            throw new RecipeValidationException("a receita ou o aparelho não correspondem à reserva assinada");
        _claimed = true;
        return Task.FromResult(_claim);
    }

    public async Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default)
    {
        if (_completed) return;
        var payload = await _collectCompletion(ct).ConfigureAwait(false);
        await _complete(payload, ct).ConfigureAwait(false);
        _completed = true;
    }

    public async Task AbortAsync(LicenseClaim claim, CancellationToken ct = default)
    {
        if (_completed || _aborted) return;
        await _abort(ct).ConfigureAwait(false);
        _aborted = true;
    }
}
