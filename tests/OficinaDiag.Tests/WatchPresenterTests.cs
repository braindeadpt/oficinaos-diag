using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using Xunit;

namespace OficinaDiag.Tests;

public class WatchPresenterTests
{
    private static readonly WatchApp Spy = new("com.ispyoo", "TheTruthSpy", WatchAppKind.Spyware);
    private static readonly WatchApp Control = new("app.trackview", "TrackView", WatchAppKind.Control);

    private static WatchPage Page(IReadOnlyList<WatchApp>? apps, string platform = "android", Action<DeviceReport>? change = null)
    {
        var report = new DeviceReport { Platform = platform, WatchApps = apps, ScreenReaders = [], UnverifiedApps = [] };
        change?.Invoke(report);
        return WatchPresenter.Build(report);
    }

    [Fact]
    public void UmaAppEspiaMandaNoResultado()
    {
        var page = Page([Spy, Control]);
        Assert.Equal(("warn", L10n.T("watch.spyware.title")), (page.Glyph, page.Title));
        Assert.Equal(2, page.Apps.Count);
        Assert.NotEmpty(page.Advice);
    }

    [Fact]
    public void SoAppsDeControloNaoAcusam() =>
        Assert.Equal(L10n.T("watch.control.title"), Page([Control]).Title);

    [Fact]
    public void NadaEncontradoNuncaDaVistoVerde()
    {
        var page = Page([]);
        Assert.Equal(("info", L10n.T("watch.none.title")), (page.Glyph, page.Title));
    }

    [Fact]
    public void PorVerificarNaoSeConfundeComNadaEncontrado()
    {
        Assert.Equal(L10n.T("watch.unread.title"), Page(null).Title);
        Assert.Equal(L10n.T("watch.ios.title"), Page(null, "ios").Title);
    }

    [Fact]
    public void UmaAssinaturaPorLerNaoSeConfundeComNadaEncontrado()
    {
        var page = Page([], change: r => r.UnverifiedApps = ["com.outra.app"]);
        Assert.Equal(("skipped", L10n.T("watch.partial.title")), (page.Glyph, page.Title));
        Assert.Equal([L10n.F("watch.signal.signers", "com.outra.app")], page.Signals);

        page = Page([], change: r => r.UnverifiedApps = null);
        Assert.Equal(L10n.T("watch.partial.title"), page.Title);
        Assert.Equal([L10n.T("watch.signal.signers.unread")], page.Signals);

        // Uma app espiã encontrada continua a mandar no resultado.
        Assert.Equal(L10n.T("watch.spyware.title"), Page([Spy], change: r => r.UnverifiedApps = null).Title);
    }

    [Fact]
    public void OsSinaisSoAparecemQuandoHaAlgoARever()
    {
        Assert.Empty(Page([]).Signals);
        var page = Page([], change: r =>
        {
            r.ScreenReaders = ["com.outra.app"];
            r.Set("security.mdm", "warn", "gestão remota ativa");
            r.Set("security.audit.verifier", "pass", "ativa");
        });
        Assert.Equal([L10n.F("watch.signal.screen", "com.outra.app"), L10n.T("watch.signal.mdm")], page.Signals);
        Assert.Equal([L10n.T("watch.signal.unread")], Page([], change: r => r.ScreenReaders = null).Signals);
    }

    [Theory]
    [InlineData("pt")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    public void TodosOsTextosExistemNasQuatroLinguas(string lang)
    {
        var texts = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            Repo.Read("src", "OficinaDiag.Core", "Localization", $"{lang}.json"))!;
        Assert.All(new[] { "spyware", "control", "none", "partial", "unread", "ios" }.SelectMany(s => new[] { "title", "body", "advice" }
                .Select(p => $"watch.{s}.{p}"))
            .Concat(new[] { "unread", "screen", "mdm", "permissions", "installpackages", "verifier", "signers", "signers.unread" }.Select(s => $"watch.signal.{s}"))
            .Append("watch.app.bysigner"),
            key => Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(key)), key));
    }
}
