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
    public void DeviceKey_EHmacSha256DoSerialEModeloComSalDoProduto()
    {
        var expected = Hmac("oficinaos.install.coruja.v1", "SERIALTESTE1\nPixelTeste");

        var actual = RecipeDeviceKey.Compute("coruja", "SERIALTESTE1", "PixelTeste");

        Assert.Equal(expected, actual);
        Assert.Equal(64, actual.Length);
        Assert.Equal(actual, actual.ToLowerInvariant());
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("tvlauncher", "SERIALTESTE1", "PixelTeste"));
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("coruja", "SERIALTESTE2", "PixelTeste"));
        Assert.NotEqual(actual, RecipeDeviceKey.Compute("coruja", "SERIALTESTE1", "OutroModelo"));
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
