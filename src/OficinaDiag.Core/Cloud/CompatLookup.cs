namespace OficinaDiag.Cloud;

public sealed record CompatLookup(
    string Nivel,
    int ConfirmadosOk,
    int Instalados,
    IReadOnlyList<string> ProblemasConhecidos);
