using OficinaDiag.Cloud;

namespace OficinaDiag.Profiles;

/// <summary>
/// Consentimento do modo técnico — sem PIN, entra quem assumir a
/// responsabilidade. Persistência só local no DiagConfig: a data e a versão
/// do texto aceite. Se a versão do aviso subir, volta a perguntar.
/// </summary>
public static class TechnicianConsent
{
    /// <summary>Versão do texto do aviso. Sobe quando as regras mudam.</summary>
    public const int CurrentTextVersion = 1;

    /// <summary>True quando a aceitação guardada cobre a versão atual do texto.</summary>
    public static bool IsAccepted(DiagConfig config) =>
        config.TechnicianConsentAt is not null
        && config.TechnicianConsentVersion == CurrentTextVersion;

    /// <summary>Regista a aceitação com a data de agora e persiste com o config.</summary>
    public static void Accept(DiagConfig config)
    {
        config.TechnicianConsentAt = DateTimeOffset.Now;
        config.TechnicianConsentVersion = CurrentTextVersion;
        config.Save();
    }
}
