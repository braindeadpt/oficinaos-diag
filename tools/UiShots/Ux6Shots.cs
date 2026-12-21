using System.IO;
using System.Windows;
using OficinaDiag;
using OficinaDiag.Devices;
using OficinaDiag.History;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Cloud;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    // A matriz mantém os nomes entre a referência inicial e a revisão do design.
    private static void CapturasUx6(string destino, string tema, DeviceReport relatorio,
        ScanHistory historico, DeviceReport entrega)
    {
        foreach (var (largura, altura) in new[] { (960, 640), (1366, 768) })
        {
            string Ficheiro(string estado) =>
                Path.Combine(destino, $"ux6-{estado}-{tema}-{largura}.png");

            void Principal(string estado, Func<Window> criar, Action<Window>? ajustar = null)
            {
                Capturar(criar, Ficheiro(estado), largura, altura, ajustar: ajustar,
                    areaEcra: new OficinaDiag.Ui.AreaEcra(0, 0, largura, altura));
            }

            var leitura = ScanProgressoCenario(erro: false);
            var inicio = leitura with
            {
                Steps = leitura.Steps.Select((s, i) => s with
                {
                    State = i == 0 ? ScanStepVisualState.Running : ScanStepVisualState.Pending
                }).ToArray(),
                CurrentStepId = "identity", SubphaseKey = null,
                BytesReceived = null, BytesEstimated = null,
                Elapsed = TimeSpan.FromSeconds(2), Percent = null
            };
            var silenciosa = leitura with
            {
                StillWorking = true, SubphaseKey = "still", Percent = null,
                BytesReceived = null, BytesEstimated = null,
                Elapsed = TimeSpan.FromMinutes(4), ExceededEstimate = true
            };

            Principal("leitura-inicio", () => ComScanProgress(new MainWindow(), inicio));
            Principal("leitura-progresso", () => ComScanProgress(new MainWindow(), leitura));
            Principal("leitura-ainda", () => ComScanProgress(new MainWindow(), silenciosa));
            Principal("leitura-erro", () => ComScanProgress(new MainWindow(), ScanProgressoCenario(erro: true)));
            Capturar(() => new ScanConsentDialog(UserProfile.Balcao), Ficheiro("leitura-consentimento"), largura, altura);

            Principal("estado", () => ComRelatorio(new MainWindow(), relatorio));
            foreach (var (estado, metodo) in new[]
            {
                ("resolver", "ShowResolver"), ("entregar", "ShowDelivery"),
                ("instalar-apresentacao", "ShowInstall"), ("instalar-indisponivel", "ShowInstall"),
            })
            {
                var report = estado == "instalar-indisponivel" ? RelatorioAndroidVelho()
                    : estado == "entregar" ? entrega : relatorio;
                Principal(estado, () => ComRelatorio(ComHistorico(historico), report),
                    w => MostrarRedesign(w, metodo, $"ux6-{estado}-{tema}-{largura}"));
            }

            // Antes do assistente, a preparação e a confirmação pertencem ao
            // fluxo de receitas. A ligação à família ainda não tem ecrã próprio.
            Principal("instalar-fase1", () => NovaJanelaCoruja(out _, falhaLeitura: false));
            Principal("instalar-fase2", () => NovaJanelaCoruja(out _, falhaLeitura: false));
            Principal("instalar-fase3", () => NovaJanelaCoruja(out _, falhaLeitura: false));
            Principal("instalar-fase4", () => NovaJanelaCoruja(out _, falhaLeitura: false), w =>
            {
                var vm = VmDe(w);
                if (!AtePlano(vm, "ux6-instalacao-plano")) return;
            });
            Capturar(() => new InstallErrorDialog(
                    "Não foi possível concluir a instalação. Verifique a ligação ao telemóvel.",
                    "Falha de comunicação durante a leitura.", true, null, ""),
                Ficheiro("instalar-erro"), largura, altura);
            Capturar(() => new CorujaTryNowDialog(), Ficheiro("falhas"), largura, altura);
            Capturar(() => new SettingsDialog(DiagConfig.Load()), Ficheiro("definicoes"), largura, altura);
        }
    }
}
