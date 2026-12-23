using System.Diagnostics;
using System.IO;
using System.Windows;

namespace OficinaDiag;

/// <summary>
/// Registo legível da execução dentro da app — a pessoa lê o que aconteceu
/// passo a passo sem sair da janela nem procurar pastas. Abrir a pasta dos
/// registos fica reservado ao perfil Técnico: para o balcão e o particular
/// o ficheiro JSONL não é leitura útil, é ruído.
/// </summary>
public sealed partial class RecipeLogDialog : Window
{
    private readonly string _auditDir;

    public RecipeLogDialog(IReadOnlyList<string> lines, string auditDir, bool technicianMode)
    {
        InitializeComponent();
        DialogFit.Attach(this);
        _auditDir = auditDir;
        Title = L10n.T("recipe.log.title");
        Caption.Text = L10n.T("recipe.log.title");
        Caption.Visibility = Visibility.Collapsed;
        LogText.Text = string.Join(Environment.NewLine, lines);
        CopyBtn.Content = L10n.Btn("recipe.log.copy");
        CloseBtn.Content = L10n.Btn("recipe.log.close");
        FolderBtn.Content = L10n.Btn("recipe.log.openfolder");
        FolderBtn.Visibility = technicianMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(LogText.Text);
            CopyBtn.Content = L10n.T("recipe.log.copied");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // O clipboard pode estar preso por outra app — o texto continua
            // selecionável na caixa, por isso não há erro para mostrar.
        }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_auditDir);
        Process.Start(new ProcessStartInfo("explorer.exe", _auditDir) { UseShellExecute = true });
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
