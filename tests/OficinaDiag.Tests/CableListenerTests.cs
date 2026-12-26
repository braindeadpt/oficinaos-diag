using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>«O telemóvel não liga»: o que se conclui do cabo, e o que nunca se conclui.</summary>
[Collection(SerialCollection.Name)] // muda a língua do programa inteiro
public sealed class CableListenerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly UsbPresence Mouse = new(@"USB\VID_258A&PID_1007\5&1", "Dispositivo composto USB", "USB");
    private static readonly UsbPresence Broken = new(@"USB\VID_0000&PID_0002\5&2", "Unknown USB Device (Device Descriptor Request Failed)", "USB", 43);
    private static readonly UsbPresence Galaxy = new(@"USB\VID_04E8&PID_6860\900000001", "SAMSUNG Mobile USB Composite Device", "USB");
    private static readonly UsbPresence Download = new(@"USB\VID_04E8&PID_685D\5&3", "SAMSUNG Mobile USB CDC Composite Device ", "USB");
    private static readonly UsbPresence Recovery = new(@"USB\VID_05AC&PID_1281\900000002", "Apple Mobile Device (Recovery Mode)", "USB");

    private static CableHeard Hear(params UsbPresence[][] readings)
    {
        var listener = new CableListener();
        CableHeard heard = new(CableSignal.Silent);
        for (var i = 0; i < readings.Length; i++) heard = listener.Observe(readings[i], null, T0.AddSeconds(2 * i));
        return heard;
    }

    [Fact]
    public void SoOQueJaLaEstavaESilencio() =>
        Assert.Equal(CableSignal.Silent, Hear([Mouse], [Mouse]).Signal);

    [Fact]
    public void NaoConseguirLerNuncaESilencio() =>
        Assert.Equal(CableSignal.Unreadable, new CableListener().Observe(null, null, T0).Signal);

    [Fact]
    public void AparelhoNovoQueNaoSeIdentificaEFalha() =>
        Assert.Equal(CableSignal.Fault, Hear([Mouse], [Mouse, Broken]).Signal);

    [Fact]
    public void FalhaQueJaLaEstavaNaoSeAtribuiAoTelemovel()
    {
        Assert.Equal(CableSignal.FaultBefore, Hear([Mouse, Broken], [Mouse, Broken]).Signal);
        // Tirar e voltar a pôr o cabo prova que era ele.
        Assert.Equal(CableSignal.Fault, Hear([Mouse, Broken], [Mouse], [Mouse, Broken]).Signal);
    }

    [Fact]
    public void ModoDeServicoVeSeMesmoJaLigado()
    {
        Assert.Equal(new CableHeard(CableSignal.Mode, "odin"), Hear([Mouse, Download]));
        Assert.Equal(new CableHeard(CableSignal.Mode, "iosrecovery"), Hear([Mouse], [Mouse, Recovery]));
    }

    [Theory]
    [InlineData("ready", CableSignal.Phone)]
    [InlineData("unauthorized", CableSignal.Phone)]
    [InlineData("fastboot", CableSignal.Mode)]
    [InlineData("offline", CableSignal.Silent)]
    public void UsaOEstadoQueADetecaoJaConhece(string state, object expected) =>
        Assert.Equal((CableSignal)expected, new CableListener().Observe([Mouse], state, T0).Signal);

    [Fact]
    public void TelemovelLigadoSemDepuracaoRespondeNaMesma()
    {
        Assert.Equal(CableSignal.Phone, Hear([Mouse], [Mouse, Galaxy]).Signal);
        Assert.Equal(CableSignal.Phone, Hear([Mouse], [Mouse, new(@"USB\VID_18D1&PID_4EE1\1", "Pixel", "WPD")]).Signal);
        Assert.Equal(CableSignal.Phone, Hear([Mouse], [Mouse, new(@"USB\VID_05AC&PID_12A8\1", "Apple Mobile Device USB Composite Device")]).Signal);
    }

    [Fact]
    public void OutroAparelhoNaoPassaPorTelemovel() =>
        Assert.Equal(new CableHeard(CableSignal.Other, Name: "USB Input Device"),
            Hear([Mouse], [Mouse, new(@"USB\VID_1234&PID_0001\1", "USB Input Device", "HIDClass")]));

    [Fact]
    public void LigaEDesligaTresVezesNumMinutoEInstavelEDepoisPassa()
    {
        var listener = new CableListener();
        listener.Observe([Mouse], null, T0);
        var at = T0;
        for (var i = 0; i < 2; i++) Drop();
        Assert.Equal(CableSignal.Phone, listener.Observe([Mouse, Galaxy], null, at).Signal);
        Drop();
        Assert.Equal(CableSignal.Unstable, listener.Observe([Mouse, Galaxy], null, at).Signal);
        Assert.Equal(CableSignal.Phone, listener.Observe([Mouse, Galaxy], null, at + CableListener.DropWindow + TimeSpan.FromSeconds(1)).Signal);

        void Drop()
        {
            listener.Observe([Mouse, Galaxy], null, at = at.AddSeconds(2));
            listener.Observe([Mouse], null, at = at.AddSeconds(2));
        }
    }

    [Fact]
    public void TodosOsTextosExistemNasQuatroLinguas()
    {
        var before = L10n.Current;
        try
        {
            foreach (var language in L10n.Languages)
            {
                L10n.Set(language);
                foreach (var signal in Enum.GetValues<CableSignal>().Where(s => s != CableSignal.Mode))
                {
                    var finding = NoPowerPresenter.Describe(new(signal, Name: "USB"));
                    Translated([finding.Title, finding.Body, .. finding.Steps]);
                }
                foreach (var mode in NoPowerPresenter.Guides(technician: true))
                {
                    var finding = NoPowerPresenter.Describe(new(CableSignal.Mode, mode));
                    var guide = NoPowerPresenter.Guide(mode, new(CableSignal.Silent));
                    Assert.NotEmpty(guide.Enter);
                    Assert.NotEmpty(guide.Exit);
                    Translated([finding.Title, finding.Body, guide.Title, guide.Purpose, guide.Care, guide.Status, .. guide.Enter, .. guide.Exit]);
                }
            }
        }
        finally { L10n.Set(before); }

        static void Translated(string[] texts)
        {
            foreach (var text in texts)
            {
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.DoesNotContain("nopower.", text);
            }
        }
    }

    [Fact]
    public void GuiaSoConfirmaOModoCerto()
    {
        Assert.True(NoPowerPresenter.Guide("odin", new(CableSignal.Mode, "odin")).Confirmed);
        Assert.False(NoPowerPresenter.Guide("odin", new(CableSignal.Mode, "edl")).Confirmed);
        Assert.False(NoPowerPresenter.Guide("odin", new(CableSignal.Phone)).Confirmed);
    }

    [Fact]
    public void CuidadoDeEntrarDesapareceQuandoJaEntrou()
    {
        Assert.NotEmpty(NoPowerPresenter.Guide("odin", new(CableSignal.Silent)).Care);
        Assert.Empty(NoPowerPresenter.Guide("odin", new(CableSignal.Mode, "odin")).Care);
        // Restaurar apaga tudo: continua a interessar dentro do modo.
        Assert.NotEmpty(NoPowerPresenter.Guide("dfu", new(CableSignal.Mode, "dfu")).Care);
    }

    [Fact]
    public void ModosDeBancadaSoNoPerfilTecnico()
    {
        Assert.DoesNotContain("edl", NoPowerPresenter.Guides(technician: false));
        Assert.Contains("edl", NoPowerPresenter.Guides(technician: true));
    }

    [Fact]
    public void DizQueTelemovelVeQuandoSoFaltaADepuracao()
    {
        // Lista real de um A10, com o número de série trocado.
        var files = new UsbPresence(@"USB\VID_04E8&PID_6860&MS_COMP_MTP&SAMSUNG_ANDROID\7&1&0&0000", "Galaxy A10", "WPD");
        var modem = new UsbPresence(@"USB\VID_04E8&PID_6860&MODEM\7&1&0&0001", "SAMSUNG Mobile USB Modem", "Modem");
        var adb = new UsbPresence(@"USB\VID_04E8&PID_6860&ADB\7&1&0&0003", "SAMSUNG Android ADB Interface", "AndroidUsbDeviceClass");
        var semDriver = new UsbPresence(@"USB\VID_18D1&PID_4EE2&MI_01\7&2", "ADB Interface", "", 28);
        var iphone = new UsbPresence(@"USB\VID_05AC&PID_12A8&MI_00\7&3", "Apple iPhone", "WPD");

        var banda = new UsbPresence(@"USB\VID_03F0&PID_0857\7&4", "HP Mobile Broadband Module", "Net");
        var camara = new UsbPresence(@"USB\VID_04A9&PID_32E1\7&5", "Canon EOS", "WPD");

        Assert.Equal("Galaxy A10", UsbPresence.AndroidWithoutDebugging([Mouse, Galaxy, files, modem]));
        Assert.Equal("Galaxy A10", UsbPresence.AndroidWithoutDebugging([banda, camara, files]));
        Assert.Null(UsbPresence.AndroidWithoutDebugging([Galaxy, files, modem, adb]));
        Assert.Null(UsbPresence.AndroidWithoutDebugging([files, semDriver]));
        Assert.Null(UsbPresence.AndroidWithoutDebugging([iphone]));
        Assert.Null(UsbPresence.AndroidWithoutDebugging([Mouse, Broken]));
        Assert.Null(UsbPresence.AndroidWithoutDebugging(null));
    }

    [Fact]
    public void PaginaAbreNoInicio()
    {
        var home = Repo.Read("src", "OficinaDiag", "Views", "HomeView.xaml");
        Assert.Contains("x:Name=\"NoPowerButton\"", home);
        Assert.Contains("x:Name=\"TroubleButton\"", home);
        Assert.Contains("NoPower_Click", home);
    }
}
