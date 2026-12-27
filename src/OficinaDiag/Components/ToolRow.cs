using System.Windows;
using System.Windows.Controls;

namespace OficinaDiag.Components;

/// <summary>
/// Uma ferramenta da Bancada: o nome, para que serve e um botão. Com o botão
/// desligado, aparece no lugar dele o motivo.
/// </summary>
public sealed class ToolRow : HeaderedContentControl
{
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(ToolRow));
    public static readonly DependencyProperty ReasonProperty =
        DependencyProperty.Register(nameof(Reason), typeof(string), typeof(ToolRow));

    public string? Description
    {
        get => (string?)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string? Reason
    {
        get => (string?)GetValue(ReasonProperty);
        set => SetValue(ReasonProperty, value);
    }
}
