using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Posse do slot de bugreport por marcador — órfão nosso vs recolha alheia.</summary>
public sealed class BugreportSlotOwnershipTests
{
    private static bool Vivo(int pid) => pid == 1111 || pid == 2222;

    [Fact]
    public void Marcadores_InstanciaVivaAlheia_Ocupado()
    {
        var files = new[] { @"C:\t\slot-SER-2222.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.BusyOther,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_PidMorto_OrdaoConfirmado()
    {
        var files = new[] { @"C:\t\slot-SER-7777.active" }; // 7777 não está vivo
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.OwnOrphan,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_ProprioPid_OrdaoConfirmado()
    {
        var files = new[] { @"C:\t\slot-SER-9999.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.OwnOrphan,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_Nenhum_SemProvaDePosse()
    {
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.NoMarkers,
            AndroidCollector.ClassifyBugreportMarkers(Array.Empty<string>(), ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_MisturaVivoEMorto_OcupadoGanha()
    {
        var files = new[] { @"C:\t\slot-SER-7777.active", @"C:\t\slot-SER-1111.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.BusyOther,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }
}
