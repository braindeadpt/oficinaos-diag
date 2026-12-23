using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag.Components;

/// <summary>Página de uma área: a conclusão primeiro, depois as medições que a sustentam.</summary>
public partial class AreaPage : UserControl
{
    private DeviceAreaView? _area;

    /// <summary>Abaixo desta largura, o desenho tirava espaço à conclusão e às medições.</summary>
    private const double InsideMinWidth = 560;

    public AreaPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => LayoutInside();
    }

    private bool _low;

    /// <summary>Desenho e linhas mais pequenos, para a página caber em ecrãs baixos.</summary>
    public bool Low
    {
        set
        {
            _low = value;
            InsidePanel.Width = value ? 124 : 172;
            InsideNote.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ReadingsTitle.Margin = new Thickness(0, value ? 12 : 20, 0, 6);
            foreach (var row in Readings.Children.OfType<Border>()) row.Padding = RowPadding;
        }
    }

    private Thickness RowPadding => new(0, _low ? 6 : 9, 0, _low ? 6 : 9);

    private void LayoutInside()
    {
        InsidePanel.Visibility = _area?.XRay is not null && ActualWidth >= InsideMinWidth ? Visibility.Visible : Visibility.Collapsed;
        // Com largura, o nome técnico fica ao lado do nome simples e a tabela tem metade da altura.
        var beside = _technician && ActualWidth >= 620;
        foreach (var grid in Readings.Children.OfType<Border>().Select(row => (Grid)row.Child))
        {
            grid.ColumnDefinitions[0].Width = new GridLength(beside ? 330 : 200);
            ((WrapPanel)grid.Children[0]).Orientation = beside ? Orientation.Horizontal : Orientation.Vertical;
        }
    }

    private bool _technician;

    /// <summary>Abre o raio-X, quando a área o tem. Só ao escolher a área.</summary>
    public void PlayInside()
    {
        UpdateLayout();
        InsidePhone.PlayInside();
    }

    public event EventHandler<DeviceAreaView>? TestRequested;
    public event EventHandler<AssistantTopic>? AssistantRequested;

    public static AssistantTopic? TopicFor(DeviceArea area) => area switch
    {
        DeviceArea.Battery => AssistantTopic.BatteryDrain,
        DeviceArea.Thermal => AssistantTopic.Hot,
        DeviceArea.Storage or DeviceArea.Performance => AssistantTopic.Slow,
        DeviceArea.Screen => AssistantTopic.Screen,
        DeviceArea.Network => AssistantTopic.Network,
        DeviceArea.Security => AssistantTopic.Selling,
        _ => null,
    };

    /// <param name="technician">Mostra o nome técnico de cada leitura, para comparar com o registo.</param>
    /// <param name="canTest">O aparelho do relatório está ligado, ou o teste não precisa dele.</param>
    public void SetArea(DeviceAreaView area, bool technician, bool canTest)
    {
        _area = area;
        var problem = area.Status is "warn" or "fail" or "skipped";
        AreaName.Text = area.Title;
        HeadlineText.Text = DeviceValueText.KeepUnits(area.Headline);
        StatusLine.Visibility = problem ? Visibility.Visible : Visibility.Collapsed;
        StatusIcon.Status = area.Status;
        StatusWord.Text = problem ? L10n.T("status." + area.Status) : "";
        ExplanationText.Text = area.Explanation;
        ExplanationText.Visibility = area.Explanation.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        AssistantButton.Content = L10n.T("area.ask");
        AssistantButton.Visibility = area.Status is "warn" or "fail" && TopicFor(area.Area) is not null
            ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Content = L10n.T(area.Area == DeviceArea.Exterior ? "area.inspect" : "status.testnow");
        TestButton.Visibility = area.CanTest && canTest ? Visibility.Visible : Visibility.Collapsed;
        Actions.Visibility = AssistantButton.Visibility == Visibility.Visible || TestButton.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;

        Chart.SetChart(area.Chart);
        InsidePhone.ShowInside(area.XRay);
        InsideNote.Text = L10n.T("area.xray.note");
        ReadingsTitle.Text = L10n.T("area.readings");
        Readings.Children.Clear();
        for (var i = 0; i < area.Readings.Count; i++) Readings.Children.Add(Row(area.Readings[i], technician, i > 0));
        _technician = technician;
        LayoutInside();
        ReadingsTitle.Visibility = ((FrameworkElement)Readings.Parent).Visibility =
            area.Readings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, area.Title);
    }

    private Border Row(AreaReading reading, bool technician, bool separator)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new WrapPanel { Margin = new Thickness(0, 0, 14, 0) };
        var label = Text(reading.Label, 14, "BodyDimBrush");
        label.Margin = new Thickness(0, 0, 10, 0);
        name.Children.Add(label);
        if (technician)
        {
            var key = Text(reading.Key, 12.5, "DimBrush");
            key.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
            key.VerticalAlignment = VerticalAlignment.Center;
            name.Children.Add(key);
        }
        grid.Children.Add(name);

        var value = new StackPanel();
        value.Children.Add(Text(DeviceValueText.Sentence(reading.Value), 14, "FgBrush", FontWeights.SemiBold));
        if (reading.Note.Length > 0) value.Children.Add(Text(DeviceValueText.Sentence(reading.Note), 13, "BodyDimBrush"));
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        var problem = reading.Status is "warn" or "fail" or "skipped";
        if (problem || reading.Status == "pass")
        {
            var icon = new StatusGlyph { Status = reading.Status, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0) };
            Grid.SetColumn(icon, 2);
            grid.Children.Add(icon);
        }

        var row = new Border { Padding = RowPadding, Child = grid };
        if (separator)
        {
            row.BorderThickness = new Thickness(0, 1, 0, 0);
            row.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        }
        var word = problem ? L10n.T("status." + reading.Status) + ". " : "";
        AutomationProperties.SetName(row, $"{reading.Label}: {word}{reading.Value}");
        return row;
    }

    private static TextBlock Text(string text, double size, string brush, FontWeight? weight = null)
    {
        var block = new TextBlock
        {
            Text = DeviceValueText.KeepUnits(text),
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_area is not null) TestRequested?.Invoke(this, _area);
    }

    private void Assistant_Click(object sender, RoutedEventArgs e)
    {
        if (_area is not null && TopicFor(_area.Area) is { } topic) AssistantRequested?.Invoke(this, topic);
    }
}
