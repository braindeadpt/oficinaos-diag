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
                else if (line.Kind == AgentLineKind.Notice) Say("assistant.title", L10n.T(line.Text));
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
            foreach (var message in Messages(Conversation)) Mark(message, 0, message.Text.Length);
            _allSelected = e.Handled = true;
        }
        else if (e.Key == Key.C && (_allSelected || _spans))
        {
            CopySelection();
            e.Handled = true;
        }
    }

    /// <summary>O «Copiar» do botão direito copia o mesmo que Ctrl+C.</summary>
    private void Conversation_Command(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy || !(_allSelected || _spans)) return;
        CopySelection();
        e.Handled = true;
    }

    private const string PrivateText = "privado";

    // Onde se carregou, para a seleção poder seguir o rato até outra mensagem.
    private TextBox? _from;
    private int _fromIndex;
    private bool _spans;

    private void Conversation_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // O botão direito abre o menu de copiar: não pode desfazer o que está marcado.
        if (e.ChangedButton != MouseButton.Left) return;
        if (_allSelected || _spans)
        {
            _allSelected = _spans = false;
            foreach (var message in Messages(Conversation)) message.Select(0, 0);
        }
        _from = null;
        if (e.Source is TextBox box && Keyboard.Modifiers != ModifierKeys.Shift) StartSelection(box, e.GetPosition(box));
    }

    private void Conversation_MouseMove(object sender, MouseEventArgs e)
    {
        if (_from is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _from = null;
            return;
        }
        if (!ExtendSelection(e.GetPosition(Conversation))) return;
        e.Handled = true;
        var y = e.GetPosition(ConversationScroll).Y;
        var outside = y < 0 ? y : Math.Max(0, y - ConversationScroll.ActualHeight);
        if (outside != 0) ConversationScroll.ScrollToVerticalOffset(ConversationScroll.VerticalOffset + outside);
    }

    /// <summary>Largar o botão acaba a seleção, mesmo fora da janela ou se outro programa ficar com o rato.</summary>
    private void Conversation_LostMouseCapture(object sender, MouseEventArgs e) => _from = null;

    /// <param name="point">Em relação à mensagem.</param>
    internal void StartSelection(TextBox box, Point point)
    {
        // A conversa privada só se seleciona uma mensagem de cada vez.
        if (IsPrivate) return;
        _from = box;
        _fromIndex = IndexAt(box, point);
    }

    /// <summary>
    /// Cada mensagem é um campo à parte. Dentro da primeira é o Windows que seleciona; quando o rato
    /// passa para outra, marca-se aqui tudo o que fica pelo meio, até se largar o botão.
    /// </summary>
    /// <param name="point">Em relação à conversa.</param>
    internal bool ExtendSelection(Point point)
    {
        if (_from is null) return false;
        var messages = Messages(Conversation).ToList();
        var from = (Message: messages.IndexOf(_from), Index: _fromIndex);
        if (from.Message < 0) return false;

        var last = messages.FindLastIndex(m => m.TranslatePoint(new Point(0, 0), Conversation).Y <= point.Y);
        var to = last < 0 ? (Message: 0, Index: 0) : (Message: last, Index: IndexAt(messages[last], Conversation.TranslatePoint(point, messages[last])));
        if (!_spans && to.Message == from.Message) return false;

        _spans = true;
        var (first, end) = from.CompareTo(to) <= 0 ? (from, to) : (to, from);
        for (var i = 0; i < messages.Count; i++)
        {
            var start = i == first.Message ? first.Index : 0;
            var stop = i < first.Message || i > end.Message ? 0 : i == end.Message ? end.Index : messages[i].Text.Length;
            Mark(messages[i], start, Math.Max(0, stop - start));
        }
        return true;
    }

    /// <summary>
    /// O WPF só começa a pintar o texto marcado de uma caixa quando ela recebe o foco ou é ligada.
    /// Sem isto, as mensagens onde nunca se carregou ficavam marcadas sem se ver.
    /// </summary>
    private static void Mark(TextBox message, int start, int length)
    {
        var wasEmpty = message.SelectionLength == 0;
        message.Select(start, length);
        if (!wasEmpty || length == 0 || message.IsKeyboardFocused) return;
        message.IsEnabled = false;
        message.IsEnabled = true;
    }

    /// <summary>A posição no texto mais perto do ponto: depois da letra, se ele cair na metade direita dela.</summary>
    private static int IndexAt(TextBox box, Point point)
    {
        if (point.Y < 0) return 0;
        if (point.Y > box.ActualHeight) return box.Text.Length;
        var index = box.GetCharacterIndexFromPoint(point, snapToText: true);
        if (index < 0) return 0;
        var middle = (box.GetRectFromCharacterIndex(index).X + box.GetRectFromCharacterIndex(index, trailingEdge: true).X) / 2;
        return point.X > middle ? Math.Min(index + 1, box.Text.Length) : index;
    }

    /// <summary>O que está marcado em várias mensagens, com o mesmo tapado que na conversa inteira.</summary>
    internal string SelectedTalk()
    {
        var parts = Messages(Conversation).Where(m => m.SelectionLength > 0)
            .Select(m => Equals(m.Tag, PrivateText) ? L10n.T("assistant.talk.private") : m.SelectedText);
        // No ecrã as unidades não se separam do número; no texto copiado são espaços normais.
        var text = string.Join(Environment.NewLine + Environment.NewLine, parts).Replace('\u00A0', ' ').Replace("\u2060", "");
        return AgentToolbox.HidePrivate(text, L10n.T("assistant.talk.phone"), L10n.T("assistant.talk.voucher"));
    }

    private void CopySelection()
    {
        if (_allSelected) CopyTalk();
        else if (SelectedTalk() is { Length: > 0 } text) ToClipboard(text);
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
        if (ToClipboard(Transcript())) ShowTranscriptStatus("assistant.talk.copied");
    }

    private void ShowTranscriptStatus(string key)
    {
        TranscriptStatus.Text = L10n.T(key);
        TranscriptStatus.Visibility = Visibility.Visible;
    }

    private bool ToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Outro programa tem a área de transferência presa.
            ShowTranscriptStatus("assistant.talk.failed");
            return false;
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
            ShowTranscriptStatus("assistant.talk.saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowTranscriptStatus("assistant.talk.failed");
        }
    }
}
