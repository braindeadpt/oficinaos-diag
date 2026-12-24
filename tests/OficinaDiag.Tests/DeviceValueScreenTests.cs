using Xunit;
using OficinaDiag.Devices;

namespace OficinaDiag.Tests;

[Collection(SerialCollection.Name)]
public sealed class DeviceValueScreenTests
{
    [Theory]
    [InlineData("zona sem resposta", "Zona sem resposta")]
    [InlineData("boa", "Boa")]
    [InlineData("iOS 17", "iOS 17")]
    [InlineData("eSIM ativo", "eSIM ativo")]
    [InlineData("arm64-v8a", "arm64-v8a")]
    [InlineData("87 %", "87 %")]
    [InlineData("", "")]
    public void FraseComecaPorMaiusculaSemEstragarNomes(string value, string expected) =>
        Assert.Equal(expected, DeviceValueText.Sentence(value));

    [Theory]
    [InlineData("94%", "94\u00A0%")]
    [InlineData("87 %", "87\u00A0%")]
    [InlineData("81.2 GB", "81,2\u00A0GB")]
    [InlineData("Android 8.1", "Android 8.1")]
    [InlineData(null, null)]
    public void MedicaoSegueALinguaDoEcra(string? value, string? expected)
    {
        var before = L10n.Current;
        try
        {
            L10n.Set("pt");
            Assert.Equal(expected, DeviceValueText.ForScreen(value));
        }
        finally { L10n.Set(before); }
    }
}
