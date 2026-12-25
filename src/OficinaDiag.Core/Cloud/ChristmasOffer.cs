namespace OficinaDiag.Cloud;

/// <summary>
/// Oferta de Natal: análise com IA sem conta nem código. A data só decide o
/// que os botões anunciam; quem abre e fecha a oferta é o servidor, porque o
/// saldo pode acabar antes do prazo.
/// </summary>
public static class ChristmasOffer
{
    public static readonly DateOnly LastDay = new(2027, 1, 16);

    /// <summary>O servidor já disse, nesta sessão, que a oferta terminou.</summary>
    public static bool Ended { get; set; }

    /// <summary>Seam das capturas: o texto não pode depender do dia em que correm.</summary>
    public static bool? Override { get; set; }

    public static bool Announced => Override ?? (!Ended && WithinDates(DateTime.UtcNow));

    public static bool WithinDates(DateTime utcNow) => DateOnly.FromDateTime(utcNow) <= LastDay;
}
