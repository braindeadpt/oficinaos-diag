namespace OficinaDiag.Install;

public sealed record CorujaInstallResult(bool Ok, string MessageKey);

/// <summary>
/// Contrato da instalação da Coruja. A instalação real é o DG-6; enquanto não
/// existir, a implementação em produção é a que devolve «Disponível em breve»
/// sem tocar no aparelho.
/// </summary>
public interface ICorujaInstaller
{
    Task<CorujaInstallResult> InstallAsync(string? voucher, CancellationToken cancellation = default);
}

/// <summary>Implementação da fase DG-UX4: apresentação sem instalação.</summary>
public sealed class PendingCorujaInstaller : ICorujaInstaller
{
    public Task<CorujaInstallResult> InstallAsync(string? voucher, CancellationToken cancellation = default) =>
        Task.FromResult(new CorujaInstallResult(false, "install.unavailable"));
}
