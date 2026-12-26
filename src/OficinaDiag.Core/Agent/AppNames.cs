namespace OficinaDiag.Agent;

/// <summary>
/// Nomes verdadeiros das aplicações que mais se tiram. O Android não os diz por
/// cabo e a IA engana-se: chamou «Google Docs» ao Google Drive.
/// </summary>
public static class AppNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["com.amazon.mShop.android.shopping"] = "Amazon",
        ["com.booking"] = "Booking",
        ["com.facebook.appmanager"] = "Facebook App Manager",
        ["com.facebook.katana"] = "Facebook",
        ["com.facebook.services"] = "Facebook Services",
        ["com.facebook.system"] = "Facebook App Installer",
        ["com.google.android.apps.docs"] = "Google Drive",
        ["com.google.android.apps.docs.editors.docs"] = "Google Docs",
        ["com.google.android.apps.docs.editors.sheets"] = "Google Sheets",
        ["com.google.android.apps.docs.editors.slides"] = "Google Slides",
        ["com.google.android.apps.magazines"] = "Google News",
        ["com.google.android.apps.maps"] = "Google Maps",
        ["com.google.android.apps.youtube.music"] = "YouTube Music",
        ["com.google.android.videos"] = "Google TV (Play Filmes)",
        ["com.google.android.youtube"] = "YouTube",
        ["com.instagram.android"] = "Instagram",
        ["com.linkedin.android"] = "LinkedIn",
        ["com.microsoft.skydrive"] = "Microsoft OneDrive",
        ["com.netflix.mediaclient"] = "Netflix",
        ["com.pinterest"] = "Pinterest",
        ["com.samsung.android.game.gamehome"] = "Game Launcher",
        ["com.samsung.android.game.gametools"] = "Game Tools",
        ["com.sec.android.app.samsungapps"] = "Galaxy Store",
        ["com.snapchat.android"] = "Snapchat",
        ["com.spotify.music"] = "Spotify",
        ["com.twitter.android"] = "X",
        ["com.zhiliaoapp.musically"] = "TikTok",
    };

    public static string? Of(string package) => Known.GetValueOrDefault(package);
}
