using OficinaDiag.Cloud;

namespace OficinaDiag.Profiles;

/// <summary>Perfil de utilização — muda vocabulário, abertura de detalhes e ações.</summary>
public enum UserProfile
{
    Particular,
    Balcao,
    Tecnico,
}

/// <summary>
/// Persistência local do perfil no DiagConfig existente. Não há estado global:
/// a app lê no arranque e guarda o valor escolhido — testes e janelas podem
/// assim usar configurações isoladas sem se pisarem.
/// </summary>
public static class ProfileStore
{
    public static string ToStorage(UserProfile profile) => profile switch
    {
        UserProfile.Balcao => "balcao",
        UserProfile.Tecnico => "tecnico",
        _ => "particular",
    };

    public static bool TryParse(string? value, out UserProfile profile)
    {
        switch ((value ?? "").Trim().ToLowerInvariant())
        {
            case "particular":
                profile = UserProfile.Particular;
                return true;
            case "balcao":
            case "balcão":
                profile = UserProfile.Balcao;
                return true;
            case "tecnico":
            case "técnico":
                profile = UserProfile.Tecnico;
                return true;
            default:
                profile = UserProfile.Particular;
                return false;
        }
    }

    /// <summary>Perfil guardado, ou null na primeira utilização/valor corrompido.</summary>
    public static UserProfile? Load(DiagConfig config) =>
        TryParse(config.Profile, out var profile) ? profile : null;

    /// <summary>Escolhe e persiste atomicamente com o resto do DiagConfig.</summary>
    public static void Save(DiagConfig config, UserProfile profile)
    {
        config.Profile = ToStorage(profile);
        config.Save();
    }
}
