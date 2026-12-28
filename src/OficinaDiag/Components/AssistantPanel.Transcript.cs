using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OficinaDiag.Agent;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>Copiar e guardar a conversa. Os telefones e o código de instalação saem tapados.</summary>
public partial class AssistantPanel
{
    /// <summary>A conversa em texto simples, pela ordem em que se leu no ecrã.</summary>
    public string Transcript() =>
        $"OficinaOS Diag, {DateTime.Now:yyyy-MM-dd HH:mm}{Environment.NewLine}{Environment.NewLine}{Talk(_turns)}{Environment.NewLine}";

    /// <summary>As respostas prontas que já se leram, para a IA continuar daí.</summary>
    public string ReadyAnswers() => Talk(_turns.Where(t => t.Line is null));

    private string Talk(IEnumerable<Turn> turns)
    {
        var text = new StringBuilder();
        void Say(string who, string what) => text.Append(L10n.T(who)).Append(": ").AppendLine(what).AppendLine();

        foreach (var turn in turns)
        {
            if (turn.Line is { } line)
            {
                if (line.Kind == AgentLineKind.Step) text.Append("  ").AppendLine(L10n.T(line.Text)).AppendLine();
                else Say(line.Kind == AgentLineKind.Person ? "assistant.talk.you" : "assistant.title", line.Private ? L10n.T("assistant.talk.private") : line.Text);
                continue;
            }
            if (turn.Written != "") Say("assistant.talk.you", turn.Written ?? (turn.Topic is { } asked ? AssistantGuide.TopicText(asked, _personal) : ""));
            if (turn.Topic is not { } topic) Say("assistant.title", L10n.T("assistant.nomatch"));
            else if (_report is not null)
            {
                var answer = AssistantGuide.Answer(topic, _report, _canApply, _canTest);
                Say("assistant.title", string.Join(Environment.NewLine, answer.Evidence.Select(e => e.Text).Prepend(answer.Text)));
            }
        }
        return AgentToolbox.HidePrivate(text.ToString(), L10n.T("assistant.talk.phone"), L10n.T("assistant.talk.voucher")).TrimEnd();
    }

    private bool _allSelected;

    /// <summary>Ctrl+A e Ctrl+C valem para a conversa toda, e não só para a mensagem onde se carregou.</summary>
    private void Conversation_KeyDown(object sender, KeyEventArgs e)
    {
        // A conversa privada não se copia inteira.
        if (Keyboard.Modifiers != ModifierKeys.Control || IsPrivate || _turns.Count == 0) return;
        if (e.Key == Key.A)
        {
            foreach (var message in Messages(Conversation)) message.SelectAll();
            _allSelected = e.Handled = true;
        }
        else if (e.Key == Key.C && _allSelected)
        {
            CopyTalk();
            e.Handled = true;
        }
    }

    private void Conversation_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_allSelected) return;
        _allSelected = false;
        foreach (var message in Messages(Conversation)) message.Select(0, 0);
    }

    private static IEnumerable<TextBox> Messages(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is TextBox message) yield return message;
            else foreach (var inner in Messages(child)) yield return inner;
        }
    }

    private void CopyTalk_Click(object sender, RoutedEventArgs e) => CopyTalk();

    private void CopyTalk()
    {
        try
        {
            Clipboard.SetText(Transcript());
            CopyTalkButton.Content = L10n.T("assistant.talk.copied");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Outro programa tem a área de transferência presa.
            CopyTalkButton.Content = L10n.T("assistant.talk.failed");
        }
    }

    private void SaveTalk_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = L10n.T("assistant.talk.filter"),
            FileName = $"conversa-{DateTime.Now:yyyyMMdd-HHmm}.txt",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, Transcript(), Encoding.UTF8);
            SaveTalkButton.Content = L10n.T("assistant.talk.saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveTalkButton.Content = L10n.T("assistant.talk.failed");
        }
    }
}
