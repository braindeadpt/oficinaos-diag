using OficinaDiag.Devices;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// A regra de bancada do <see cref="DevicePick"/>: um aparelho utilizável
/// toma o lugar de um titular morto, mas um segundo aparelho utilizável
/// nunca rouba o primeiro. O caso real que motivou a regra: um processo
/// qualquer a escutar na porta 5557 faz o adb inventar um
/// `emulator-5556 offline` fantasma — se ele chegar primeiro, o telemóvel
/// real ligado a seguir tem de tomar a bancada, em qualquer ordem de
/// anexação.
/// </summary>
public sealed class DevicePickTests
{
    private static DetectedDevice Real(string state = "ready") =>
        new(DeviceKind.Android, state == "ready" ? "R00TEST0001" : "R00TEST0001!", "Android", state);

    private static DetectedDevice Fantasma() =>
        new(DeviceKind.Android, "emulator-5556!", "Android (offline)", "offline");

    [Fact]
    public void ComOAssistenteATrabalhar_SoOTelemovelDele_OuOModoDeInstalacao_FicaComOLugar()
    {
        const string held = "R00TEST0001";
        var iphone = new DetectedDevice(DeviceKind.Ios, "00008020-TESTE", "iPhone/iPad", "ready");
        var odin = new DetectedDevice(DeviceKind.Android, @"USB\VID_04E8&PID_685D\1", "Android", "odin");
        Assert.False(DevicePick.ShouldTakeBench(null, iphone, held));
        Assert.False(DevicePick.ShouldTakeBench(odin, iphone, held));
        Assert.True(DevicePick.ShouldTakeBench(null, odin, held));
        Assert.True(DevicePick.ShouldTakeBench(null, Real("unauthorized"), held));
        Assert.True(DevicePick.ShouldTakeBench(null, iphone));
    }

    [Fact]
    public void BancadaVazia_AceitaQualquerEstado()
    {
        // Mesmo um aparelho por autorizar entra — a UI precisa dele para
        // instruir o operador («autorizar no telefone»).
        Assert.True(DevicePick.ShouldTakeBench(null, Real("unauthorized")));
        Assert.True(DevicePick.ShouldTakeBench(null, Fantasma()));
        Assert.True(DevicePick.ShouldTakeBench(null, Real()));
    }

    [Fact]
    public void CandidatoReady_TomaBancadaDeTitularOffline()
    {
        // O caso do incidente: o fantasma chegou primeiro, o Samsung real
        // liga-se a seguir — tem de tomar o lugar.
        Assert.True(DevicePick.ShouldTakeBench(Fantasma(), Real()));
    }

    [Fact]
    public void CandidatoReady_TomaBancadaDeTitularPorAutorizar()
    {
        Assert.True(DevicePick.ShouldTakeBench(Real("unauthorized"), Real()));
    }

    [Fact]
    public void FantasmaOffline_NaoRoubaBancadaDeAparelhoReal()
    {
        // O inverso: o Samsung já lá está e o fantasma aparece depois —
        // não acontece nada.
        Assert.False(DevicePick.ShouldTakeBench(Real(), Fantasma()));
    }

    [Fact]
    public void SegundoAparelhoReady_NuncaRoubaOPrimeiro()
    {
        // A regra histórica mantém-se: quem está a trabalhar não é
        // interrompido por outro telemóvel ligado a meio.
        var outro = new DetectedDevice(DeviceKind.Android, "OUTRO123", "Android");
        Assert.False(DevicePick.ShouldTakeBench(Real(), outro));
    }

    [Fact]
    public void CandidatoNaoReady_NuncaRouba()
    {
        // Trocar um morto por outro morto não melhora nada — e ping-pong
        // entre dois aparelhos em sofrimento seria pior do que ficar quieto.
        Assert.False(DevicePick.ShouldTakeBench(Fantasma(), Real("unauthorized")));
        Assert.False(DevicePick.ShouldTakeBench(Real("unauthorized"), Fantasma()));
    }

    [Fact]
    public void AparelhoQueSara_EleProprioTomaABancada()
    {
        // Um offline que fica ready aparece com id novo (sem o '!'): é um
        // candidato ready contra um titular morto — mesmo que seja o mesmo
        // telemóvel, a regra genérica já o deixa entrar.
        Assert.True(DevicePick.ShouldTakeBench(Real("offline"), Real()));
    }

    [Fact]
    public void AsDuasOrdensDeAnexacao_ConvergemParaOAparelhoReal()
    {
        // Simulação da ronda de arranque com a regra aplicada como o
        // AttachDevice a aplica: o titular inicial é o primeiro a chegar e
        // cada anexação seguinte consulta o ShouldTakeBench.
        static string Simula(bool fantasmaPrimeiro)
        {
            var ordem = fantasmaPrimeiro
                ? new[] { Fantasma(), Real() }
                : new[] { Real(), Fantasma() };
            DetectedDevice? bancada = null;
            foreach (var d in ordem)
                if (DevicePick.ShouldTakeBench(bancada, d))
                    bancada = d;
            return bancada!.Id;
        }

        Assert.Equal("R00TEST0001", Simula(fantasmaPrimeiro: true));
        Assert.Equal("R00TEST0001", Simula(fantasmaPrimeiro: false));
    }
}
