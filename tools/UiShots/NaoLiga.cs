using System.IO;
using System.Windows;
using OficinaDiag;
using OficinaDiag.Devices;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    /// <summary>«O telemóvel não liga»: cada resposta do cabo e os guias, com listas USB fixas.</summary>
    private static void CapturasNaoLiga(string destino, string tema)
    {
        var avariado = new UsbPresence(@"USB\VID_0000&PID_0002\1", "Unknown USB Device", "USB", 43);
        var download = new UsbPresence(@"USB\VID_04E8&PID_685D\1", "SAMSUNG Mobile USB CDC Composite Device", "USB");

        Caso("silencio", 1280, 800, null, null);
        Caso("silencio", 960, 640, null, null);
        Caso("contacto", 1280, 800, avariado, null);
        Caso("download", 1280, 800, download, null);
        Caso("guia-samsung", 1366, 768, null, "odin");
        Caso("guia-samsung-confirmado", 1280, 800, download, "odin");
        Caso("guia-iphone-dfu", 1366, 768, null, "dfu");
        Caso("guia-iphone-dfu", 960, 640, null, "dfu");
        Caso("tecnico-edl", 1280, 800, null, "edl", tecnico: true);
        Caso("tecnico", 1280, 800, null, null, tecnico: true);
        var lingua = L10n.Current;
        try
        {
            L10n.Set("xx");
            Caso("xx", 1280, 800, null, null);
        }
        finally { L10n.Set(lingua); }
        SemDepuracao(1280, 800);
        SemDepuracao(960, 640);

        // O Windows já vê o telemóvel: a página diz qual e abre o guia sozinha.
        void SemDepuracao(double largura, double altura)
        {
            var caso = $"ligar-sem-depuracao-{tema}-{largura:0}";
            Capturar(() => new MainWindow(), Path.Combine(destino, caso + ".png"), largura, altura,
                areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, altura), ajustar: w =>
                {
                    var inicio = (HomeView)w.FindName("HomeScreen");
                    inicio.IsHitTestVisible = false;
                    inicio.UsbSource = () => [new UsbPresence(@"USB\VID_04E8&PID_6860&MS_COMP_MTP\1", "Galaxy A10", "WPD")];
                    Verificar($"{caso}: diz que telemóvel vê", Esperar(() =>
                    {
                        _ = inicio.ListenUsbAsync();
                        return inicio.SeenWithoutDebugging == "Galaxy A10";
                    }, 5000));
                    w.UpdateLayout();
                    Verificar($"{caso}: guia aberto", ((FrameworkElement)inicio.FindName("HowToPanel")).IsVisible);
                    var ligacao = (FrameworkElement)inicio.FindName("HowToButton");
                    Verificar($"{caso}: a moldura fica à volta do texto", ligacao.ActualWidth is > 0 and < 200);
                });
        }

        void Caso(string nome, double largura, double altura, UsbPresence? novo, string? guia, bool tecnico = false)
        {
            var caso = $"naoliga-{nome}-{tema}-{largura:0}";
            Capturar(() => new MainWindow(), Path.Combine(destino, caso + ".png"), largura, altura,
                areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, altura), ajustar: w =>
                {
                    var inicio = (HomeView)w.FindName("HomeScreen");
                    var pagina = (NoPowerView)inicio.FindName("NoPowerPanel");
                    // O rato da máquina não pode realçar botões nas imagens.
                    pagina.IsHitTestVisible = false;
                    var leituras = 0;
                    // A primeira leitura é o computador sem o telemóvel; só depois ele aparece.
                    pagina.Source = () => Interlocked.Increment(ref leituras) == 1 || novo is null ? [] : [novo];
                    inicio.SetTechnician(tecnico);
                    inicio.OpenNoPower();
                    var esperado = novo is null ? CableSignal.Silent : novo.Failed ? CableSignal.Fault : CableSignal.Mode;
                    Verificar($"{caso}: o cabo diz {esperado}", Esperar(() =>
                    {
                        _ = pagina.ListenAsync();
                        return leituras > 1 && pagina.Heard.Signal == esperado;
                    }, 5000));
                    if (guia is not null) pagina.ShowGuide(guia);
                    w.UpdateLayout();
                    Verificar($"{caso}: página visível", pagina.IsVisible);
                    Ux6AcoesVisiveis(w, caso, "BackButton", "HeardCard");
                });
        }
    }
}
