namespace OficinaDiag.Agent;

/// <summary>
/// O serviço de espionagem com IA. Fica escondido até estar provado num telemóvel a sério
/// e com os textos revistos.
/// </summary>
public static class WatchService
{
    /// <summary>Seam das capturas.</summary>
    public static bool? Override { get; set; }

    public static bool Available =>
        Override ?? Environment.GetEnvironmentVariable("OFICINAOS_WATCH_SERVICE") == "1";
}

/// <summary>O que a pessoa escolheu, no ecrã do programa.</summary>
public enum WatchDecision { Leave, GetHelp, Clean }
