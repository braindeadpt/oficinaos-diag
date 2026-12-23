using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>Índice do telemóvel: o resumo e cada área com o seu estado e valor curto.</summary>
public partial class AreaList : UserControl
{
    private readonly List<(DeviceArea? Area, Button Button, TextBlock? Value, bool Repeats)> _buttons = [];

    public AreaList() => InitializeComponent();

    private bool _low;

    /// <summary>Linhas mais juntas, para a lista caber em ecrãs baixos.</summary>
    public bool Low
    {
        get => _low;
        set
        {
            if (value == _low) return;
            _low = value;
            foreach (var (_, button, text, repeats) in _buttons) Fit(button, text, repeats);
        }
    }

    private void Tighten(TextBlock text, double height)
    {
        text.LineHeight = _low ? height : double.NaN;
        text.LineStackingStrategy = _low ? LineStackingStrategy.BlockLineHeight : LineStackingStrategy.MaxHeight;
    }

    /// <param name="repeats">O texto só diz por palavras o que o ícone já mostra.</param>
    private void Fit(Button button, TextBlock? text, bool repeats)
    {
        if (text is not null)
        {
            text.Visibility = _low && repeats ? Visibility.Collapsed : Visibility.Visible;
            Tighten(text, 16);
            Tighten((TextBlock)((Panel)text.Parent).Children[0], 17);
        }
        button.Padding = _low ? new Thickness(10, 0, 10, 0) : new Thickness(10, 5, 10, 5);
        button.MinHeight = _low ? 27 : 40;
        button.Margin = new Thickness(0, 0, 0, _low ? 0 : 1);
    }

    /// <summary>null é o resumo.</summary>
    public event EventHandler<DeviceArea?>? Selected;

    public void SetAreas(IReadOnlyList<DeviceAreaView> areas, DeviceArea? selected)
    {
        // Reconstruir a lista tirava o foco a quem navega com o teclado.
        var focused = _buttons.FindIndex(b => b.Button.IsKeyboardFocused);
        Items.Children.Clear();
        _buttons.Clear();
        Add(null, L10n.T("areas.summary"), "", "");
        foreach (var area in areas) Add(area.Area, area.Title, area.Summary, area.Status);
        Mark(selected);
        AutomationProperties.SetName(this, L10n.T("areas.title"));
        if (focused >= 0 && focused < _buttons.Count) _buttons[focused].Button.Focus();
    }

    public void Mark(DeviceArea? selected)
    {
        foreach (var (area, button, _, _) in _buttons)
        {
            var active = area == selected;
            button.Tag = active ? "ativo" : null;
            AutomationProperties.SetItemStatus(button, active ? L10n.T("areas.selected") : "");
        }
    }

    private void Add(DeviceArea? area, string title, string summary, string status)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        if (status.Length > 0)
            content.Children.Add(new StatusGlyph
            {
                Status = status,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
            });
        var text = new StackPanel();
        var name = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        text.Children.Add(name);
        TextBlock? value = null;
        if (summary.Length > 0)
        {
            value = new TextBlock { Text = Devices.DeviceValueText.Sentence(summary), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            value.SetResourceReference(TextBlock.ForegroundProperty, "BodyDimBrush");
            text.Children.Add(value);
        }
        Grid.SetColumn(text, status.Length > 0 ? 1 : 0);
        if (status.Length == 0) Grid.SetColumnSpan(text, 2);
        content.Children.Add(text);

        var button = new Button
        {
            Style = (Style)FindResource("AreaButton"),
            Content = content,
            ToolTip = summary.Length > 0 ? summary : null,
        };
        var repeats = status is "pass" or "skipped"
            && string.Equals(summary, DeviceAreasPresenter.StatusWord(status), StringComparison.OrdinalIgnoreCase);
        Fit(button, value, repeats);
        // Um aviso ou uma falha tem de se ouvir, não só ver.
        var word = status is "warn" or "fail" or "skipped" ? L10n.T("status." + status) + ". " : "";
        AutomationProperties.SetName(button, summary.Length == 0 ? title : $"{title}. {word}{summary}");
        button.Click += (_, _) => Selected?.Invoke(this, area);
        _buttons.Add((area, button, value, repeats));
        Items.Children.Add(button);
    }
}
