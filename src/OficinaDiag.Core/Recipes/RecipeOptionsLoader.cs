using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Recipes;

/// <summary>
/// Lê as opções dinâmicas de uma entrada `choice` com `optionsFrom` — a ação
/// é sempre de leitura (validado no loader) e cada linha do stdout vira uma
/// opção, com o prefixo declarado retirado (ex.: «package:»). Falhas de
/// leitura devolvem lista vazia: o técnico continua sem a lista, como na
/// manutenção antiga.
/// </summary>
public static class RecipeOptionsLoader
{
    public static async Task<IReadOnlyList<string>> LoadAsync(
        RecipeOptionsSource source,
        DeviceExec exec,
        string targetSerial,
        CancellationToken ct = default)
    {
        var definition = RecipeActionRegistry.Default.Require(source.Action);
        DeviceCommand command;
        try
        {
            command = await definition.CreateAsync(source.Params, new RecipeActionContext(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }

        DeviceExecResult result;
        try
        {
            result = await exec.ExecuteAsync(targetSerial, command, 10000, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return [];
        }
        if (!result.Started || !result.ExitOk || result.TimedOut || result.Cancelled || result.Rejected)
            return [];

        var options = new List<string>();
        foreach (var rawLine in (result.StandardOutput ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (source.StripPrefix is { } prefix)
            {
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                line = line[prefix.Length..].Trim();
            }
            if (line.Length > 0 && !options.Contains(line, StringComparer.Ordinal))
                options.Add(line);
        }
        return options;
    }
}
