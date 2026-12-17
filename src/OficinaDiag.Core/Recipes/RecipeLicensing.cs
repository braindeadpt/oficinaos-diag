using System.Security.Cryptography;
using System.Text;

namespace OficinaDiag.Recipes;

/// <summary>Envelope assinado tal como a Cloud o entrega — ainda não confiado.</summary>
public sealed record SignedRecipeEnvelope(string KeyId, string Manifest, string Sig);

/// <summary>Entrada de artefacto entregue pela Cloud num claim autorizado.</summary>
public sealed record RecipeArtifactEntry(
    string Id,
    string Url,
    string Version,
    string Sha256,
    string ApkCertSha256);

/// <summary>Reserva de instalação. Em receitas grátis os campos de Cloud ficam vazios.</summary>
public sealed record LicenseClaim(
    string? InstallId,
    SignedRecipeEnvelope? RecipeEnvelope,
    IReadOnlyList<RecipeArtifactEntry> Artifacts,
    bool Free = false);

/// <summary>
/// Fronteira de autorização das instalações pagas. O motor chama Claim antes do
/// ponto sem retorno, Complete só depois da verificação final e Abort quando a
/// execução pára antes desse ponto. Nenhuma implementação vê serial em claro.
/// </summary>
public interface ILicenseGate
{
    Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default);
    Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default);
    Task AbortAsync(LicenseClaim claim, CancellationToken ct = default);
}

/// <summary>Receitas embutidas/grátis não reservam crédito, mas passam pelo mesmo caminho.</summary>
public sealed class FreeLicenseGate : ILicenseGate
{
    public static FreeLicenseGate Instance { get; } = new();

    public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default)
    {
        if (recipe.IsPaid)
            throw new RecipeValidationException("receita paga exige um license gate da Cloud e manifesto assinado");
        return Task.FromResult(new LicenseClaim(null, null, [], Free: true));
    }

    public Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;

    public Task AbortAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// HMAC-SHA256(chave = sal público do produto, mensagem = serial + "\n" + modelo),
/// hex minúsculas. O sal é público por desenho: a privacidade vem de não ser
/// reversível sem enumerar seriais, e a contagem é apenas estável por produto.
///
/// CONGELADO: o sal «oficinaos.install.<produto>.v1» nunca pode mudar —
/// a Cloud usa a mesma fórmula para as reinstalações grátis e o suporte, por
/// isso qualquer alteração quebrava a reconciliação de instalações já vendidas.
/// Os vetores literais em RecipeLicensingTests falham se alguém mexer nisto.
/// </summary>
public static class RecipeDeviceKey
{
    public static string Compute(string product, string serial, string model)
    {
        if (string.IsNullOrWhiteSpace(product)) throw new ArgumentException("produto vazio", nameof(product));
        if (string.IsNullOrWhiteSpace(serial)) throw new ArgumentException("serial vazio", nameof(serial));
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("modelo vazio", nameof(model));

        var normalizedProduct = product.Trim().ToLowerInvariant();
        var salt = Encoding.UTF8.GetBytes("oficinaos.install." + normalizedProduct + ".v1");
        var message = Encoding.UTF8.GetBytes(serial + "\n" + model);
        var hash = HMACSHA256.HashData(salt, message);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
