using System.Security.Cryptography;
using System.Text;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class RecipeLicensingTests
{
    [Fact]
    public async Task FreeLicenseGate_RecusaReceitaPaga()
    {
        var recipe = RecipeLoader.Load(PaidManifest);

        var ex = await Assert.ThrowsAsync<RecipeValidationException>(() =>
            FreeLicenseGate.Instance.ClaimAsync(recipe, new string('a', 64)));
        Assert.Contains("receita paga", ex.Message);
    }

    [Fact]
    public async Task FreeLicenseGate_AceitaReceitaGratisSemReserva()
    {
        var recipe = RecipeLoader.Load(PaidManifest.Replace("\"product\": \"coruja\"", "\"product\": null"));

        var claim = await FreeLicenseGate.Instance.ClaimAsync(recipe, new string('a', 64));

        Assert.True(claim.Free);
        Assert.Null(claim.InstallId);
    }

    [Fact]
    public void DeviceKey_VetorFixoDaCloud_NaoRecomputado()
    {
        // Vetor fixo partilhado com a Cloud: se isto falhar, a fórmula mudou e
        // as reinstalações grátis e o suporte deixam de reconhecer aparelhos.
        // É literal de propósito — recomputar o HMAC no teste esconderia a regressão.
        var actual = RecipeDeviceKey.Compute("coruja", "SERIALTESTE1", "PixelTeste");

        Assert.Equal("ec558b90e8573bad9ef32d39a87f540ed70173055beb05a0c8c91fb24ea3bb6a", actual);
        Assert.Equal(64, actual.Length);
        Assert.Equal(actual, actual.ToLowerInvariant());
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("tvlauncher", "SERIALTESTE1", "PixelTeste"));
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("coruja", "SERIALTESTE2", "PixelTeste"));
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("coruja", "SERIALTESTE1", "OutroModelo"));
    }

    [Fact]
    public void DeviceKey_SalCongeladoEPinDoFormato()
    {
        // O sal é «oficinaos.install.<produto>.v1» com o produto em minúsculas —
        // congelado porque a Cloud usa a mesma fórmula para reinstalações grátis
        // e suporte. Este pin fixa o formato e a normalização: mexer no sal, na
        // versão ou no casing falha aqui.
        Assert.Equal(
            Hmac("oficinaos.install.tvlauncher.v1", "SERIALTESTE1\nPixelTeste"),
            RecipeDeviceKey.Compute("tvlauncher", "SERIALTESTE1", "PixelTeste"));
        Assert.Equal(
            RecipeDeviceKey.Compute("coruja", "SERIALTESTE1", "PixelTeste"),
            RecipeDeviceKey.Compute("  CORUJA ", "SERIALTESTE1", "PixelTeste"));
    }

    private static string Hmac(string salt, string message)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(salt));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(message))).ToLowerInvariant();
    }

    private const string PaidManifest = """
    {
      "schemaVersion": 1,
      "id": "test.licensing",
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
