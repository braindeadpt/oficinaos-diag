using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

namespace OficinaDiag.Components;

/// <summary>Detalhes técnicos colapsáveis — único sítio do redesenho onde a mono domina.</summary>
public partial class TechDetails : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(TechDetails),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty DetailsTextProperty =
        DependencyProperty.Register(nameof(DetailsText), typeof(string), typeof(TechDetails),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(TechDetails),
            new PropertyMetadata(false, OnContentChanged));

    public TechDetails()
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

    public event EventHandler? Opened;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string DetailsText
    {
        get => (string)GetValue(DetailsTextProperty);
        set => SetValue(DetailsTextProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((TechDetails)d).UpdateText();

    private void UpdateText()
    {
        HeaderText.Text = string.IsNullOrWhiteSpace(Title) ? L10n.T("techdetails.title") : Title;
        DetailsTextBlock.Text = DetailsText;
        DetailsPanel.Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
        ChevronText.RenderTransform = new RotateTransform(IsOpen ? 90 : 0);
        ChevronText.RenderTransformOrigin = new Point(0.5, 0.5);
        AutomationProperties.SetName(HeaderButton, HeaderText.Text);
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        IsOpen = !IsOpen;
        if (IsOpen) Opened?.Invoke(this, EventArgs.Empty);
    }
}
