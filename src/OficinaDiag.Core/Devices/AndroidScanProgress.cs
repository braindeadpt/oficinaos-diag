namespace OficinaDiag.Devices;

/// <summary>
/// Passo de recolha Android que começou agora. `StepNumber` é 1-based: a UI
/// mostra «passo 2/6 — bateria» sem expor comandos adb ao operador.
/// </summary>
public sealed record AndroidScanProgress(string StepId, int StepNumber, int TotalSteps);
