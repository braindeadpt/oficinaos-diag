using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OficinaDiag.Components;

/// <summary>Cartão de oferta/sugestão com preço explícito e ação única.</summary>
public partial class OfferCard : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(OfferCard),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(OfferCard),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty PriceTextProperty =
        DependencyProperty.Register(nameof(PriceText), typeof(string), typeof(OfferCard),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty ActionTextProperty =
        DependencyProperty.Register(nameof(ActionText), typeof(string), typeof(OfferCard),
            new PropertyMetadata("", OnContentChanged));
    public static readonly DependencyProperty IsPromotionalPriceProperty =
        DependencyProperty.Register(nameof(IsPromotionalPrice), typeof(bool), typeof(OfferCard),
            new PropertyMetadata(false, OnContentChanged));

    public OfferCard()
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

    public event EventHandler? ActionRequested;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string PriceText
    {
        get => (string)GetValue(PriceTextProperty);
        set => SetValue(PriceTextProperty, value);
    }

    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public bool IsPromotionalPrice
    {
        get => (bool)GetValue(IsPromotionalPriceProperty);
        set => SetValue(IsPromotionalPriceProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((OfferCard)d).UpdateText();

    private void UpdateText()
    {
        BodyText.Inlines.Clear();
        BodyText.Inlines.Add(new Run(Title) { FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrWhiteSpace(Description))
        {
            var description = new Run(" " + Description);
            description.SetResourceReference(Run.ForegroundProperty, "BodyDimBrush");
            BodyText.Inlines.Add(description);
        }
        PriceTextBlock.Text = PriceText;
        PriceTextBlock.SetResourceReference(TextBlock.ForegroundProperty,
            IsPromotionalPrice ? "SuccessTextBrush" : "FgBrush");
        ActionButton.Content = string.IsNullOrWhiteSpace(ActionText) ? L10n.T("offer.action") : ActionText;
        AutomationProperties.SetName(ActionButton, ActionButton.Content?.ToString() ?? "");
        AutomationProperties.SetName(this, $"{Title}. {PriceText}");
    }

    private void Action_Click(object sender, RoutedEventArgs e) =>
        ActionRequested?.Invoke(this, EventArgs.Empty);
}
