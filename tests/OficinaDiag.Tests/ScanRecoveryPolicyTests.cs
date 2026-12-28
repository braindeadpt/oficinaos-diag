using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class ScanRecoveryPolicyTests
{
    [Theory]
    [InlineData(null, false, false, true)]
    [InlineData("A!", false, false, true)]
    [InlineData("A", true, false, false)]
    [InlineData("B", true, false, true)]
    [InlineData(null, false, true, false)]
    public void IdentificaPerdaSemConfundirCancelamento(string? next, bool ready, bool cancelled, bool expected) =>
        Assert.Equal(expected, ScanRecoveryPolicy.IsDeviceLoss("A", next, ready, cancelled));
}
