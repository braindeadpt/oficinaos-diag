using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OficinaDiag.Recipes;

public sealed class RecipeSignatureException : Exception
{
    public RecipeSignatureException(string reason, string message) : base(message) => Reason = reason;
    public string Reason { get; }
}

/// <summary>
/// Loader de receitas pagas recebidas da Cloud. Verifica o envelope ECDSA antes
/// de interpretar um único byte do manifesto como JSON; sem chave pública real,
/// a constante vazia recusa tudo (falha fechada).
/// </summary>
public static class SignedRecipeLoader
{
    /// <summary>
    /// Chave pública EC P-256 (SubjectPublicKeyInfo, base64) do catálogo de
    /// receitas, gerada offline pelo dono — não é segredo. A privada nunca
    /// sai da posse dele; se a constante ficar vazia, recusa todos os envelopes.
    /// </summary>
    internal const string CatalogSigningPublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEOTgCEEopwnoRiilXTwBL3g36gZXwkbaYF2O9iL3k0LJzMYk7mv2L0UTZM7AB4IOcW2/FwAsUBgVXsI6hiFSIZA==";

    /// <summary>Costura de teste, no mesmo padrão do UpdateChecker; produção usa a constante.</summary>
    internal static string ActiveCatalogSigningPublicKey = CatalogSigningPublicKey;

    private const string KnownCatalogKeyId = "catalog-1";
    private const int MaxManifestBytes = 256 * 1024;
    private static readonly Regex Base64Pattern = new(@"\A(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?\z", RegexOptions.Compiled);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static Recipe LoadSigned(
        string envelopeJson,
        string? expectedProduct = null,
        RecipeActionRegistry? registry = null)
    {
        var envelope = ParseEnvelope(envelopeJson);
        var manifestBytes = DecodeBase64Strict(envelope.Manifest, MaxManifestBytes, "manifest");
        var signature = DecodeBase64Strict(envelope.Sig, 128, "sig");
        if (signature.Length != 64)
            throw new RecipeSignatureException("signature-shape", "assinatura P1363 tem de ter 64 bytes");
        if (envelope.KeyId != KnownCatalogKeyId)
            throw new RecipeSignatureException("unknown-key-id", "keyId desconhecido no envelope");

        var publicKey = ActiveCatalogSigningPublicKey;
        if (string.IsNullOrWhiteSpace(publicKey))
            throw new RecipeSignatureException("catalog-key-empty", "a chave pública do catálogo está vazia");

        bool valid;
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            valid = ec.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            throw new RecipeSignatureException("catalog-key-invalid", "chave pública do catálogo inválida");
        }
        if (!valid)
            throw new RecipeSignatureException("signature-invalid", "assinatura do manifesto inválida");

        string manifestJson;
        try
        {
            manifestJson = StrictUtf8.GetString(manifestBytes);
        }
        catch (DecoderFallbackException)
        {
            throw new RecipeSignatureException("manifest-utf8", "manifesto não é UTF-8 válido");
        }

        var recipe = RecipeLoader.Load(manifestJson, registry);
        if (recipe.Product is null)
            throw new RecipeSignatureException("manifest-not-paid", "manifesto assinado sem produto");
        if (expectedProduct is not null && recipe.Product != expectedProduct)
            throw new RecipeSignatureException("product-mismatch", "produto do manifesto não corresponde ao claim");
        return recipe;
    }

    private static SignedRecipeEnvelope ParseEnvelope(string envelopeJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(envelopeJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new RecipeSignatureException("envelope-shape", "envelope tem de ser objeto");
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name is not ("keyId" or "manifest" or "sig"))
                    throw new RecipeSignatureException("envelope-shape", "campo desconhecido no envelope: " + prop.Name);
            }
            var keyId = RequiredString(root, "keyId");
            var manifest = RequiredString(root, "manifest");
            var sig = RequiredString(root, "sig");
            if (keyId.Length is 0 or > 100)
                throw new RecipeSignatureException("envelope-shape", "keyId inválido");
            return new SignedRecipeEnvelope(keyId, manifest, sig);
        }
        catch (JsonException)
        {
            throw new RecipeSignatureException("envelope-json", "envelope não é JSON válido");
        }
    }

    private static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new RecipeSignatureException("envelope-shape", name + " em falta no envelope");
        return value.GetString()!;
    }

    private static byte[] DecodeBase64Strict(string value, int maxBytes, string field)
    {
        if (!Base64Pattern.IsMatch(value))
            throw new RecipeSignatureException(field + "-base64", field + " não é base64 canónico");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value); }
        catch (FormatException)
        {
            throw new RecipeSignatureException(field + "-base64", field + " não é base64 válido");
        }
        if (bytes.Length == 0 || bytes.Length > maxBytes || Convert.ToBase64String(bytes) != value)
            throw new RecipeSignatureException(field + "-base64", field + " não é base64 canónico");
        return bytes;
    }
}
