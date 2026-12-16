namespace OficinaDiag.Devices.Exec;

/// <summary>
/// Uma ação concreta sobre o equipamento: o comando tipado, a verificação
/// opcional e a ação inversa quando existe. É a unidade que gestores,
/// manutenção e — no DG-2 — receitas produzem; nunca uma linha shell solta.
/// </summary>
public sealed record DeviceAction(
    string Id,
    DeviceRisk Risco,
    DeviceCommand Comando,
    DeviceCommand? Verificar = null,
    DeviceAction? Desfazer = null,
    string? ChaveTextoConfirmacao = null);


internal static class DeviceActionAuditExtensions
{
    /// <summary>Versão serializável da ação inversa, sem delegados nem texto de UI.</summary>
    public static DeviceAuditUndo ToAuditUndo(this DeviceAction action) =>
        new(action.Comando.Id, action.Comando.AuditArguments);
}
