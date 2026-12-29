using System.IO;
using System.Windows;
using System.Windows.Controls;

using OficinaDiag;
using OficinaDiag.Components;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Profiles;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    private static void ProvarRepararEEntregar()
    {
        Console.WriteLine("== reparar e entregar por perfil ==");
        ThemeManager.Apply(ThemeManager.Claro);
        L10n.Set("pt");
        var plano = ResolutionPlanner.Build(RelatorioAtual());
        foreach (var perfil in new[] { UserProfile.Balcao, UserProfile.Particular, UserProfile.Tecnico })
        {
            var pessoal = perfil == UserProfile.Particular;
            var tecnico = perfil == UserProfile.Tecnico;
            var reparar = new ResolverView();
            reparar.SetContext(null, RelatorioAtual());
            reparar.SetPlan(plano, tecnico, true, true, pessoal);
            var janela = new Window { Width = 700, Height = 480, Content = reparar };
            Abrir(janela);
            try
            {
                var caixas = Descendentes<CheckBox>(reparar).ToList();
                var aplicar = (Button)reparar.FindName("ApplyButton");
                var eventos = new List<IReadOnlyList<ResolverAction>>();
                reparar.ApplyRequested += (_, a) => eventos.Add(a);
                Verificar($"reparar {perfil}: opções e aplicar disponíveis",
                    caixas.Count > 0 && caixas.Any(c => c.IsChecked == true)
                    && aplicar.IsVisible && aplicar.IsEnabled);
                foreach (var caixa in caixas) caixa.IsChecked = false;
                Respirar();
                Verificar($"reparar {perfil}: sem seleção não aplica",
                    aplicar.IsVisible && !aplicar.IsEnabled && eventos.Count == 0);
                reparar.SetPlan(plano, tecnico, true, true, pessoal);
                Respirar();
                caixas = Descendentes<CheckBox>(reparar).ToList();
                Verificar($"reparar {perfil}: reconstruir mantém os passos desmarcados",
                    caixas.Count > 0 && caixas.All(c => c.IsChecked == false) && !aplicar.IsEnabled);
                if (caixas.Count > 0) caixas[0].IsChecked = true;
                Respirar();
                var bounds = aplicar.TransformToAncestor(reparar).TransformBounds(new Rect(aplicar.RenderSize));
                Verificar($"reparar {perfil}: aplicar acessível a 700x480",
                    caixas.Count > 0 && aplicar.IsVisible && aplicar.IsEnabled && aplicar.ActualWidth > 0
                    && bounds.Left >= -1 && bounds.Top >= -1
                    && bounds.Right <= reparar.ActualWidth + 1 && bounds.Bottom <= reparar.ActualHeight + 1);
                var clicou = caixas.Count > 0 && Clicar(aplicar);
                Verificar($"reparar {perfil}: envia apenas a ação escolhida",
                    clicou && eventos.Count == 1 && eventos[0].Count == 1);
                reparar.SetPlan(plano, tecnico, false, true, pessoal);
                Verificar($"reparar {perfil}: aplicar bloqueado sem aparelho",
                    ((Button)reparar.FindName("ApplyButton")).IsEnabled == false);
            }
            finally { Fechar(janela); }

            var entregar = new DeliveryView();
            entregar.SetPlan(DeliveryPlanner.Build(RelatorioAtual(), null), true, pessoal, RelatorioAtual());
            janela = new Window { Width = 700, Height = 480, Content = entregar };
            Abrir(janela);
            try
            {
                var pedidos = new List<string>();
                entregar.DeliverRequested += (_, _) => pedidos.Add("entrega");
                entregar.NextDeviceRequested += (_, _) => pedidos.Add("seguinte");
                entregar.DiagnosisRequested += (_, _) => pedidos.Add("diagnóstico");
                entregar.ExportRequested += (_, _) => pedidos.Add("exportar");
                entregar.QrRequested += (_, _) => pedidos.Add("qr");
                entregar.LabelRequested += (_, _) => pedidos.Add("etiqueta");
                entregar.InsuranceRequested += (_, _) => pedidos.Add("seguro");
                var painel = (StackPanel)entregar.FindName("ActionsPanel");
                Verificar($"entregar {perfil}: primeira leitura com falha assinalada",
                    ((StatusGlyph)entregar.FindName("ResultGlyph")).IsVisible
                    && (pessoal || ((TextBlock)entregar.FindName("DeliverHint")).Text.Contains(L10n.T("delivery.review"))));
                var atalhos = (StackPanel)entregar.FindName("QuickActions");
                var scroll = (ScrollViewer)entregar.FindName("PageScroll");
                var partilha = Descendentes<Button>(atalhos).ToList();
                Verificar($"entregar {perfil}: exportar e QR cabem sem deslocar a 700x480",
                    partilha.Count == 2 && partilha.All(b =>
                    {
                        var rect = b.TransformToAncestor(scroll).TransformBounds(new Rect(b.RenderSize));
                        return b.IsVisible && b.ActualWidth > 0 && rect.Left >= -1 && rect.Top >= -1
                            && rect.Right <= scroll.ViewportWidth + 1 && rect.Bottom <= scroll.ViewportHeight + 1;
                    }));
                var botoes = partilha.Concat(Descendentes<Button>(painel)).ToList();
                bool Acionar(string texto) => botoes.FirstOrDefault(b => Equals(b.Content, texto)) is { } b && Clicar(b);
                Verificar($"entregar {perfil}: ações do perfil",
                    botoes.Count == (pessoal ? 2 : 4)
                    && Acionar(L10n.T("delivery.report.action")) && Acionar(L10n.T("delivery.qr.action"))
                    && (pessoal || (Acionar(L10n.T("delivery.label.action")) && Acionar(L10n.T("delivery.insurance.action"))))
                    && pedidos.SequenceEqual(pessoal ? new[] { "exportar", "qr" } : new[] { "exportar", "qr", "etiqueta", "seguro" }));
                pedidos.Clear();
                var diagnostico = (Button)entregar.FindName("DiagnosisButton");
                var entregarBotao = (Button)entregar.FindName("DeliverButton");
                diagnostico.BringIntoView();
                Respirar();
                var voltou = diagnostico.IsVisible && diagnostico.IsEnabled && Clicar(diagnostico);
                var entregou = pessoal ? !entregarBotao.IsVisible
                    : entregarBotao.IsVisible && entregarBotao.IsEnabled && Clicar(entregarBotao);
                Verificar($"entregar {perfil}: voltar ao diagnóstico e ação principal",
                    voltou && entregou && pedidos.SequenceEqual(pessoal
                        ? new[] { "diagnóstico" } : new[] { "diagnóstico", "entrega" }));
                pedidos.Clear();
                entregar.SetPlan(new DeliveryPlan(false, null, DateTimeOffset.UtcNow, [], true, "hoje"), true, pessoal);
                var avancou = pessoal ? !entregarBotao.IsVisible : Clicar(entregarBotao);
                Verificar($"entregar {perfil}: entrega concluída avança quando disponível",
                    avancou && pedidos.SequenceEqual(pessoal ? Array.Empty<string>() : new[] { "seguinte" }));
                janela.Width = 1100;
                Respirar();
                Verificar($"entregar {perfil}: ao alargar, ações na lateral sem duplicados",
                    !atalhos.IsVisible && atalhos.Children.Count == 0 && painel.IsVisible
                    && Descendentes<Button>(painel).Count() == (pessoal ? 2 : 4));
            }
            finally { Fechar(janela); }
        }
    }

    private static void CapturarRepararEntregar(string destino, string tema, OficinaDiag.Ui.AreaEcra area, DeviceReport relatorio)
    {
        foreach (var (nome, perfil, resolver) in new[]
        {
            ("reparar-selecao", UserProfile.Tecnico, true),
            ("entregar-leitura-unica", UserProfile.Balcao, false),
            ("entregar-particular", UserProfile.Particular, false)
        })
        {
            Capturar(() =>
            {
                var janela = ComRelatorio(new MainWindow(), relatorio);
                Definir(janela, "_profile", perfil);
                ((AppHeader)janela.FindName("RedesignHeader")).CurrentProfile = perfil;
                return janela;
            }, Path.Combine(destino, $"{nome}-{tema}.png"), 700, 480, areaEcra: area,
                ajustar: w =>
                {
                    MostrarRedesign(w, resolver ? "ShowResolver" : "ShowDelivery", $"{nome}-{tema}");
                    Respirar();
                    if (resolver && w.FindName("ResolverScreen") is ResolverView reparar)
                    {
                        reparar.SetPlan(ResolutionPlanner.Build(relatorio), true, true, true);
                        Respirar();
                        Clicar((Button)reparar.FindName("ReviewButton"));
                    }
                    else if (!resolver && w.FindName("DeliveryScreen") is DeliveryView entregar)
                    {
                        entregar.SetPlan(DeliveryPlanner.Build(relatorio, null), true, perfil == UserProfile.Particular, relatorio);
                    }
                    Respirar();
                });
        }
    }
}
