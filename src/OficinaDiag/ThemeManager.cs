using System.Windows;
using Microsoft.Win32;

namespace OficinaDiag;

/// <summary>
/// Troca o ResourceDictionary claro/escuro em runtime — todos os
/// DynamicResource (brushes, fontes, estilos) resolvem outra vez nas janelas
/// abertas. Há um só design; "system" e o legado "fluent" resolvem para o
/// claro/escuro do Windows no arranque.
/// </summary>
public static class ThemeManager
{
    public const string Claro = "claro";
    public const string Escuro = "escuro";
    public const string System = "system";

    /// <summary>
    /// Preferência legada do design único. `terminal`/`win95` migram para
    /// aqui sem erro; na prática comporta-se como `system` no redesenho.
    /// </summary>
    public const string Fluent = "fluent";

    /// <summary>Temas visuais que existem em Themes/ — os únicos capturáveis.</summary>
    public static readonly string[] All = [Claro, Escuro];

    /// <summary>Tema visual efetivo ("claro" ou "escuro"), já depois do sistema.</summary>
    public static string Current { get; private set; } = Claro;

    /// <summary>Preferência guardada ("system", "claro", "escuro" ou legado "fluent").</summary>
    public static string Preference { get; private set; } = System;

    /// <summary>Tema mudou — janelas re-aplicam textos e medidas dependentes.</summary>
    public static event Action? Changed;

    static ThemeManager()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            SystemEvents.UserPreferenceChanged += (_, _) =>
            {
                if (Preference is not (System or Fluent)) return;
                var app = Application.Current;
                app?.Dispatcher?.BeginInvoke(new Action(() => Apply(Preference)));
            };
        }
        catch { /* sem sessão interativa: o arranque já escolheu o tema do registo */ }
    }

    /// <summary>
    /// Normaliza nomes antigos e sinónimos para a preferência nova. A migração
    /// terminal/win95 → fluent é deliberada (decisão DG-UX); fluent é o alias
    /// legado do design único e resolve como seguir o Windows.
    /// </summary>
    public static string NormalizePreference(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "claro" or "light" => Claro,
        "escuro" or "dark" => Escuro,
        "terminal" or "win95" or "fluent" => Fluent,
        _ => System,
    };

    public static void Apply(string name)
    {
        var preference = NormalizePreference(name);
        var resolved = Resolve(preference);
        // Assembly-qualified: um pack URI sem `;component` resolve contra o
        // assembly de entrada, o que só por acaso é a app (o tools/UiShots
        // hospeda as janelas noutro processo para tirar capturas).
        var uri = $"pack://application:,,,/OficinaDiag;component/Themes/{resolved}.xaml";
        var previous = Current;
        var merged = Application.Current.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
            if (merged[i].Source?.OriginalString.Contains("/Themes/") == true)
                merged.RemoveAt(i);
        merged.Add(new ResourceDictionary { Source = new Uri(uri) });
        Preference = preference;
        Current = resolved;
        if (previous == resolved && Application.Current.Resources.MergedDictionaries.Count > 0) return;
        Changed?.Invoke();
    }

    /// <summary>Preferência automática → o tema claro/escuro atual do Windows.</summary>
    public static string Resolve(string preference) => preference switch
    {
        Claro => Claro,
        Escuro => Escuro,
        _ => DetectWindowsTheme(),
    };

    private static string DetectWindowsTheme()
    {
        if (!OperatingSystem.IsWindows()) return Claro;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            // AppsUseLightTheme: 1/omisso = claro; 0 = escuro.
            return key?.GetValue("AppsUseLightTheme") is int useLight && useLight == 0
                ? Escuro
                : Claro;
        }
        catch { return Claro; }
    }
}
