using System.Text.RegularExpressions;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O menu de sessão (hambúrguer no cabeçalho, sempre visível) é o único
/// caminho a partir do Início para as ferramentas de apoio. Se um botão deixar
/// de aparecer no <c>SessionMenu_Click</c> — ou o cabeçalho deixar de abrir o
/// menu — a ferramenta fica órfã: existe no ecrã legado mas ninguém a encontra.
/// Este teste é a guarda: falha antes disso acontecer.
/// </summary>
public sealed class ToolPathTests
{
    // Ferramentas que têm de ter caminho a partir do Início, pelo nome do botão
    // no ecrã legado que o menu aciona.
    private static readonly (string Botao, string Ferramenta)[] Obrigatorias =
    {
        ("MirrorButton", "espelho do ecrã"),
        ("AppsButton", "apps"),
        ("ServiceButton", "modelos de serviço"),
        ("MaintenanceAiButton", "manutenção IA"),
        ("LogButton", "enviar log"),
        ("UpdateButton", "atualizar"),
    };

    private static string CorpoDoMenu()
    {
        var fonte = Repo.Read("src", "OficinaDiag", "MainWindow.Session.cs");
        var inicio = fonte.IndexOf("private void SessionMenu_Click", StringComparison.Ordinal);
        Assert.True(inicio >= 0, "SessionMenu_Click não encontrado — o menu de sessão desapareceu");
        var fim = fonte.IndexOf("\n    private ", inicio + 30, StringComparison.Ordinal);
        Assert.True(fim > inicio, "corpo do SessionMenu_Click não delimitado");
        // Comentários fora antes da procura: uma entrada comentada com "//"
        // não é caminho nenhum e a regex não a pode contar como presente.
        return Regex.Replace(fonte[inicio..fim], @"//[^\n]*", "");
    }

    [Fact]
    public void CadaFerramentaTemEntradaNoMenuDeSessao()
    {
        var corpo = CorpoDoMenu();
        foreach (var (botao, ferramenta) in Obrigatorias)
        {
            Assert.True(
                Regex.IsMatch(corpo, $@"\bTool\s*\(\s*{botao}\b"),
                $"{ferramenta} ({botao}) sem entrada no menu de sessão — ficou sem caminho a partir do Início");
        }
    }

    [Fact]
    public void CabecalhoAbreOMenuDeSessao()
    {
        var xaml = Repo.Read("src", "OficinaDiag", "MainWindow.xaml");
        Assert.Contains("MenuRequested=\"SessionMenu_Click\"", xaml);
    }

    [Fact]
    public void BotaoExisteNoEcraLegado()
    {
        // Uma entrada de menu que aciona um botão inexistente é caminho partido
        // à mesma — a referência tem de existir no XAML da janela.
        var xaml = Repo.Read("src", "OficinaDiag", "MainWindow.xaml");
        foreach (var (botao, ferramenta) in Obrigatorias)
            Assert.Contains($"x:Name=\"{botao}\"", xaml, StringComparison.Ordinal);
    }
}
