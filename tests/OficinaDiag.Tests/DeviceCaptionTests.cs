using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class DeviceCaptionTests
{
    [Theory]
    [InlineData("ABC12345", "•• 2345")]
    [InlineData("ABC12345!", "•• 2345")]
    [InlineData("00008110-001234567890ABCD", "•• ABCD")]
    [InlineData("000011122233334444", "•• 4444")]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("1234", "")]
    [InlineData("unknown", "")]
    [InlineData("null", "")]
    [InlineData("00000000", "")]
    [InlineData("USB\\VID_1234&PID_5678", "")]
    [InlineData("192.168.1.2:5555", "")]
    [InlineData("localhost:5555", "")]
    [InlineData("adb-ABC123._adb-tls-connect._tcp", "")]
    [InlineData("emulator-5554!", "")]
    [InlineData("ABC123?", "")]
    public void ShortIdAceitaApenasSeriaisPlausiveis(string? id, string expected) =>
        Assert.Equal(expected, DeviceCaption.ShortId(id));

    [Fact]
    public void DistingueNomesIguaisQuandoOsSufixosDiferem()
    {
        Assert.Equal("Android · •• 1234", DeviceCaption.Label("Android", "ABC1234!"));
        Assert.Equal("Android · •• 5678", DeviceCaption.Label("Android", "XYZ5678"));
    }

    [Fact]
    public void MascaraIdJaPresenteSemDuplicar()
    {
        Assert.Equal("Android (•• 1234)", DeviceCaption.Label("Android (ABC1234!)", "ABC1234!"));
        Assert.Equal("Android · •• 1234", DeviceCaption.Label("Android · •• 1234", "ABC1234"));
    }

    [Fact]
    public void IdSemNomeUsaNomeLocalizado()
    {
        var label = DeviceCaption.Label("ABC1234!", "ABC1234!");
        Assert.EndsWith(" · •• 1234", label);
        Assert.DoesNotContain("ABC1234", label);
    }

    [Fact]
    public void NomeSemIdMantemLegibilidade() =>
        Assert.Equal("iPhone/iPad", DeviceCaption.Label("iPhone/iPad", null));
}
