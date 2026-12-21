using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using OficinaDiag.Presentation;
using OficinaDiag.Install;
using OficinaDiag.Views;

namespace UiShots;

internal static partial class Program
{
    private static void ProvarValeDeSessaoInstalar()
    {
        var view = new InstallView();
        var primeiro = new InstallPlan(CorujaCompatibility.Compatible, "Pixel A", "14",
            TvBoxVerdict.Unknown, "Google", "Pixel A", 34);
        view.SetPlan(primeiro);
        var caixa = (TextBox)view.FindName("VoucherBox");
        var aplicar = (Button)view.FindName("ApplyVoucherButton");
        string? Pendente() => typeof(InstallView).GetField("_pendingVoucher",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view) as string;
        void Aplicar()
        {
            caixa.Text = "OD-ABCD-1234";
            aplicar.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        Aplicar();
        Verificar("vale: código válido fica pendente", Pendente() is not null);
        view.SetPlan(primeiro with { });
        Verificar("vale: redesenhar o mesmo plano preserva o código", Pendente() is not null && caixa.Text.Length > 0);
        view.SetPlan(primeiro with { DeviceName = "Pixel B" });
        Verificar("vale: outro alvo limpa o código", Pendente() is null && caixa.Text.Length == 0);
        view.SetPlan(primeiro);
        Aplicar();
        view.SetPlan(primeiro with { Compatibility = CorujaCompatibility.TooOld });
        Verificar("vale: plano incompatível limpa o código", Pendente() is null && caixa.Text.Length == 0);
        view.SetPlan(primeiro);
        Aplicar();
        view.ClearSession();
        Verificar("vale: terminar sessão limpa o código", Pendente() is null && caixa.Text.Length == 0);
    }
}
