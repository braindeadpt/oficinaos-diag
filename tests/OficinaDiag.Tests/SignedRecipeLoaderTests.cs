using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// A chave usada aqui é efémera e vive só no teste. O contrato provado é o da
/// adenda DG-5: envelope base64, ECDSA P-256/SHA-256/P1363 sobre os bytes do
/// manifesto, keyId conhecido e constante vazia sempre fechada.
/// </summary>
public sealed class SignedRecipeLoaderTests
{
    [Fact]
    public void EnvelopeAssinadoComChaveConhecida_CarregaDepoisDaAssinatura()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest);

        WithCatalogKey(key, () =>
        {
            var recipe = SignedRecipeLoader.LoadSigned(envelope, expectedProduct: "coruja");
            Assert.Equal("coruja", recipe.Product);
            Assert.Equal("test.signed", recipe.Id);
            Assert.Equal("1.0.0", recipe.Version);
        });
    }

    [Fact]
    public void ManifestoAssinadoComChaveErrada_ERecusado()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(signingKey, PaidManifest);

        WithCatalogKey(wrongKey, () =>
        {
            var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
            Assert.Equal("signature-invalid", ex.Reason);
        });
    }

    [Fact]
    public void ConstantePublicaVazia_RecusaTodosOsEnvelopes()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest);
        var previous = SignedRecipeLoader.ActiveCatalogSigningPublicKey;
        SignedRecipeLoader.ActiveCatalogSigningPublicKey = "";
        try
        {
            var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
            Assert.Equal("catalog-key-empty", ex.Reason);
        }
        finally
        {
            SignedRecipeLoader.ActiveCatalogSigningPublicKey = previous;
        }
    }

    [Fact]
    public void ConstantePublicaEChaveP256ValidaENuncaVazia()
    {
        // A chave de produção é pública e não é segredo — mas se a constante
        // ficar vazia ou corrompida num edit, o fail-closed esconderia o erro:
        // tudo seria recusado sem ninguém perceber porquê.
        Assert.False(string.IsNullOrWhiteSpace(SignedRecipeLoader.CatalogSigningPublicKey));
        var bytes = Convert.FromBase64String(SignedRecipeLoader.CatalogSigningPublicKey);
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(bytes, out _);
        var parameters = ec.ExportParameters(false);
        Assert.Equal("ECDsa", ec.SignatureAlgorithm);
        Assert.Equal(32, parameters.Q.X!.Length); // P-256: coordenadas de 32 bytes
        Assert.Equal(32, parameters.Q.Y!.Length);
        Assert.Null(parameters.D); // só a parte pública — a privada nunca entra no repo
    }

    [Fact]
    public void KeyIdDesconhecido_ERecusadoMesmoComAssinaturaValida()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest).Replace("catalog-1", "catalog-desconhecido");

        WithCatalogKey(key, () =>
        {
            var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
            Assert.Equal("unknown-key-id", ex.Reason);
        });
    }

    [Fact]
    public void ManifestoAdulteradoDepoisDeAssinado_ERecusadoAntesDoLoader()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var originalBytes = Encoding.UTF8.GetBytes(PaidManifest);
        var signature = key.SignData(originalBytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var tamperedBytes = Encoding.UTF8.GetBytes(PaidManifest);
        tamperedBytes[20] ^= 1;
        var envelope = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["keyId"] = "catalog-1",
            ["manifest"] = Convert.ToBase64String(tamperedBytes),
            ["sig"] = Convert.ToBase64String(signature),
        });

        WithCatalogKey(key, () =>
        {
            var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
            Assert.Equal("signature-invalid", ex.Reason);
        });
    }

    [Fact]
    public void ProdutoDiferenteDoClaim_ERecusado()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest);

        WithCatalogKey(key, () =>
        {
            var ex = Assert.Throws<RecipeSignatureException>(() =>
                SignedRecipeLoader.LoadSigned(envelope, expectedProduct: "tvlauncher"));
            Assert.Equal("product-mismatch", ex.Reason);
        });
    }

    [Fact]
    public void ManifestoGratisMesmoAssinado_NaoPassaPeloLoaderPago()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest.Replace("\"product\": \"coruja\"", "\"product\": null"));

        WithCatalogKey(key, () =>
        {
            var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
            Assert.Equal("manifest-not-paid", ex.Reason);
        });
    }

    [Fact]
    public void Base64NaoCanonico_ERecusado()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignEnvelope(key, PaidManifest).Replace("\"sig\":\"", "\"sig\":\"!!!!");

        var ex = Assert.Throws<RecipeSignatureException>(() => SignedRecipeLoader.LoadSigned(envelope));
        Assert.Equal("sig-base64", ex.Reason);
    }

    private static void WithCatalogKey(ECDsa key, Action action)
    {
        var previous = SignedRecipeLoader.ActiveCatalogSigningPublicKey;
        SignedRecipeLoader.ActiveCatalogSigningPublicKey =
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        try { action(); }
        finally { SignedRecipeLoader.ActiveCatalogSigningPublicKey = previous; }
    }

    private static string SignEnvelope(ECDsa key, string manifest) =>
        SignEnvelopeBytes(key, Encoding.UTF8.GetBytes(manifest));

    private static string SignEnvelopeBytes(ECDsa key, byte[] manifestBytes)
    {
        var signature = key.SignData(manifestBytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["keyId"] = "catalog-1",
            ["manifest"] = Convert.ToBase64String(manifestBytes),
            ["sig"] = Convert.ToBase64String(signature),
        });
    }

    private const string PaidManifest = """
    {
      "schemaVersion": 1,
      "id": "test.signed",
      "version": "1.0.0",
      "product": "coruja",
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "low_power", "value": "0" }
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
}
