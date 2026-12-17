using System.Windows;
using System.Windows.Automation;

namespace OficinaDiag.Components;

/// <summary>
/// Aviso reversível com ação de desfazer. Apesar do nome histórico, não é uma
/// pill colorida de estado: é texto com uma ação visível e reversível.
/// </summary>
public partial class ReversibleChip : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(ReversibleChip),
            new PropertyMetadata("", OnTextChanged));

    public ReversibleChip()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            L10n.Changed -= UpdateText;
            L10n.Changed += UpdateText;
            UpdateText();
        };
        Unloaded += (_, _) => L10n.Changed -= UpdateText;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ReversibleChip)d).UpdateText();

    private void UpdateText()
    {
        Label.Text = string.IsNullOrWhiteSpace(Text) ? L10n.T("chip.reversible") : Text;
        AutomationProperties.SetName(this, Label.Text);
    }
}
