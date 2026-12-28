using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Profiles;

namespace UiShots;

internal static partial class Program
{
    private static void ProvarNavegacao()
    {
        Console.WriteLine("== navegação por perfil ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        var relatorio = RelatorioAtual();
        foreach (var perfil in new[] { UserProfile.Balcao, UserProfile.Particular, UserProfile.Tecnico })
        {
            var tecnico = perfil == UserProfile.Tecnico;
            var janela = ComRelatorio(new MainWindow { Width = 700, Height = 480 }, relatorio);
            Definir(janela, "_profile", perfil);
            Abrir(janela);
            try
            {
                var nav = (DeviceNav)janela.FindName("RedesignNav");
                var botoes = new[] { "EstadoButton", "ResolverButton", "InstalarButton", "EntregarButton", "BancadaButton" };
                var vistas = new[] { "StateScreen", "ResolverScreen", "InstallScreen", "DeliveryScreen", "WorkbenchScreen" };
                Verificar($"navegação {perfil}: separadores no relatório",
                    nav.IsVisible && botoes.Take(4).All(n => nav.FindName(n) is Button { IsVisible: true })
                    && (nav.FindName(botoes[4]) is Button { IsVisible: true }) == tecnico);
                bool Cabe(Button b)
                {
                    if (!b.IsVisible || b.ActualWidth <= 0 || b.ActualHeight <= 0) return false;
                    var limites = b.TransformToAncestor(nav).TransformBounds(new Rect(b.RenderSize));
                    return limites.Left >= -1 && limites.Top >= -1
                        && limites.Right <= nav.ActualWidth + 1 && limites.Bottom <= nav.ActualHeight + 1;
                }
                Verificar($"navegação {perfil}: separadores cabem na janela mínima",
                    botoes.Take(tecnico ? 5 : 4).All(n => nav.FindName(n) is Button b && Cabe(b)));
                if (perfil == UserProfile.Particular)
                    Verificar("navegação particular: nome do relatório",
                        (nav.FindName("EntregarButton") as Button)?.Content as string == L10n.T("ux.personal.report"));
                for (var i = 0; i < (tecnico ? 5 : 4); i++)
                {
                    if (nav.FindName(botoes[i]) is not Button botao)
                    {
                        Verificar($"navegação {perfil}: {botoes[i]} existe", false);
                        continue;
                    }
                    var clicou = Clicar(botao);
                    Respirar();
                    Verificar($"navegação {perfil}: {botoes[i]} abre a página",
                        clicou && janela.FindName(vistas[i]) is FrameworkElement { IsVisible: true }
                        && AutomationProperties.GetItemStatus(botao) == L10n.T("nav.current"));
                }
                if (tecnico && janela.FindName("WorkbenchBackButton") is Button voltar)
                {
                    var clicou = Clicar(voltar);
                    Respirar();
                    Verificar("navegação técnico: voltar da bancada restaura relatório",
                        clicou && (janela.FindName("DeliveryScreen") as FrameworkElement)?.IsVisible == true);
                }

                var criarMenu = typeof(MainWindow).GetMethod("BuildSessionMenu", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var menu = (ContextMenu)criarMenu.Invoke(janela, [nav])!;
                bool Tem(string chave) => menu.Items.OfType<MenuItem>().Any(m => Equals(m.Header, L10n.T(chave)));
                Verificar($"navegação {perfil}: grupos do menu com relatório",
                    Tem("nav.reportActions") && Tem("nav.shopActions") == (perfil != UserProfile.Particular)
                    && Tem("nav.tools") == tecnico);
                string Rotulo(string nome)
                {
                    var b = (Button)janela.FindName(nome);
                    return (b.Parent is ToolRow row ? row.Header : b.Content)?.ToString() ?? "";
                }
                bool GrupoTem(string chave, string botao) => menu.Items.OfType<MenuItem>()
                    .Where(m => Equals(m.Header, L10n.T(chave)))
                    .SelectMany(m => m.Items.OfType<MenuItem>()).Any(m => Equals(m.Header, Rotulo(botao)));
                Verificar($"navegação {perfil}: ações de loja no menu",
                    perfil == UserProfile.Particular || (GrupoTem("nav.shopActions", "ServiceButton")
                        && GrupoTem("nav.shopActions", "ChecklistButton")));
                Verificar($"navegação {perfil}: ferramentas do perfil técnico",
                    !tecnico || new[] { "BenchButton", "PerfButton", "DeepButton", "MirrorButton", "AppsButton",
                        "MaintenanceButton", "CompareButton", "AiButton", "MaintenanceAiButton", "LogButton" }
                        .All(b => GrupoTem("nav.tools", b)));
                if (tecnico)
                {
                    // Abrir o painel e voltar sem iniciar medições nem comandos USB.
                    var phone = new DetectedDevice(DeviceKind.Android, "NAVTEST1729", "Android");
                    Definir(janela, "_reportDeviceId", phone.Id);
                    ChamarMainWindow(janela, "AttachDevice", phone);
                    Clicar((Button)janela.FindName("BenchButton"));
                    Verificar("navegação: SCAN+ bloqueia a mudança de secção enquanto está aberto",
                        janela.HasInteractive && !nav.IsEnabled);
                    Clicar((Button)janela.FindName("InteractiveBackButton"));
                    Respirar();
                    Verificar("navegação: sair do SCAN+ devolve a navegação à página de origem",
                        !janela.HasInteractive && nav.IsEnabled
                        && janela.FindName("DeliveryScreen") is FrameworkElement { IsVisible: true }
                        && Clicar((Button)nav.FindName("EstadoButton"))
                        && janela.FindName("StateScreen") is FrameworkElement { IsVisible: true });
                    var segundo = new DetectedDevice(DeviceKind.Android, "NAVTEST1730", "Android");
                    ChamarMainWindow(janela, "AttachDevice", segundo);
                    bool PodeTrocar()
                    {
                        var aparelhos = new ContextMenu();
                        ChamarMainWindow(janela, "AddDeviceItems", aparelhos.Items);
                        return aparelhos.Items.OfType<MenuItem>().Any(m => m.IsEnabled);
                    }
                    var livre = PodeTrocar();
                    Definir(janela, "_sendBusy", true);
                    var aEnviar = PodeTrocar();
                    Definir(janela, "_sendBusy", false);
                    Verificar("navegação: trocar de aparelho fica desligado durante um envio", livre && !aEnviar);
                    ChamarMainWindow(janela, "DetachDevice", segundo);
                    ChamarMainWindow(janela, "DetachDevice", phone);
                    // Uma escolha feita no menu antigo não pode terminar o trabalho seguinte.
                    var outro = RelatorioAtual();
                    Definir(janela, "_report", outro);
                    menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, L10n.T("ux.end")))
                        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Verificar("navegação: um menu antigo não fecha o relatório novo",
                        ReferenceEquals(outro, typeof(MainWindow).GetField("_report",
                            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(janela)));
                }
            }
            finally { Fechar(janela); }

            var semRelatorio = new MainWindow { Width = 700, Height = 480 };
            Definir(semRelatorio, "_profile", perfil);
            Abrir(semRelatorio);
            try
            {
                var criarMenu = typeof(MainWindow).GetMethod("BuildSessionMenu", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var menu = (ContextMenu)criarMenu.Invoke(semRelatorio, [semRelatorio])!;
                Verificar($"navegação {perfil}: menu sem relatório",
                    !menu.Items.OfType<MenuItem>().Any(m => Equals(m.Header, L10n.T("nav.reportActions"))));
                var instalar = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, L10n.T("ux.prepare")));
                if (instalar is not null)
                {
                    instalar.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Respirar();
                    var nav = (DeviceNav)semRelatorio.FindName("RedesignNav");
                    var inicio = nav.FindName("EstadoButton") as Button;
                    Verificar($"navegação {perfil}: instalar sem relatório permite voltar ao início",
                        (semRelatorio.FindName("InstallScreen") as FrameworkElement)?.IsVisible == true
                        && inicio is { IsVisible: true } && inicio.Content as string == L10n.T("nav.home")
                        && nav.FindName("ResolverButton") is Button { IsVisible: false }
                        && nav.FindName("EntregarButton") is Button { IsVisible: false });
                    if (tecnico && inicio is not null)
                        ProvarRegressoAoInicio(semRelatorio, nav, inicio);
                    else if (inicio is not null) Clicar(inicio);
                    Respirar();
                    Verificar($"navegação {perfil}: início sem relatório",
                        (semRelatorio.FindName("HomeScreen") as FrameworkElement)?.IsVisible == true);
                }
                else Verificar($"navegação {perfil}: entrada de instalar", false);
            }
            finally { Fechar(semRelatorio); }
        }
    }

    private static void ProvarRegressoAoInicio(MainWindow janela, DeviceNav nav, Button inicio)
    {
        Clicar((Button)nav.FindName("BancadaButton"));
        Respirar();
        // O mesmo que guardar as Definições com a Bancada aberta.
        typeof(MainWindow).GetMethod("UpdateRedesignReport", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(janela, null);
        ChamarMainWindow(janela, "RestoreTab", "bancada");
        Respirar();
        // Simular o aparelho que chegou na Bancada sem iniciar telemetria.
        var phone = new DetectedDevice(DeviceKind.Android, "NAV-DEFERRED", "Android");
        Definir(janela, "_current", phone);
        Clicar((Button)janela.FindName("WorkbenchBackButton"));
        Respirar();
        Verificar("navegação: vindo de Instalar sem relatório, Voltar recupera Instalar mesmo depois das Definições",
            janela.FindName("InstallScreen") is FrameworkElement { IsVisible: true });

        var automatico = typeof(MainWindow).GetField("_autoScanAoLigar", BindingFlags.NonPublic | BindingFlags.Static)!;
        var anterior = automatico.GetValue(null);
        var barra = (FrameworkElement)janela.FindName("BusyBar");
        var visibilidade = barra.Visibility;
        try
        {
            // Observar o agendamento. A barra visível impede ReadPhoneAsync
            // de iniciar uma recolha real sobre o aparelho sintético.
            barra.Visibility = Visibility.Visible;
            automatico.SetValue(null, true);
            Clicar(inicio);
            Respirar();
            var tentativas = (HashSet<string>)typeof(MainWindow)
                .GetField("_autoScanAttempted", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(janela)!;
            Verificar("navegação: Início retoma a leitura adiada na Bancada após passar por Instalar",
                tentativas.Contains(phone.Id));
        }
        finally
        {
            automatico.SetValue(null, anterior);
            barra.Visibility = visibilidade;
        }
    }
}
