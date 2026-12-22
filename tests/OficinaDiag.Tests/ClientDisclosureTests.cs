using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Reports;
using Xunit;

namespace OficinaDiag.Tests;

public class ClientDisclosureTests
{
    [Fact]
    public void DefaultsExcludePrivateFieldsAndIdentifiers()
    {
        var report = new DeviceReport();
        report.Device.Serial = "SERIAL_PRIVATE_123";
        report.Notes = "NOTE_PRIVATE_456";
        report.PhotoPaths.Add("PHOTO_PRIVATE_789.png");
        report.Set("identity.imei", "info", "IMEI_PRIVATE_987");
        var html = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure());
        Assert.DoesNotContain("SERIAL_PRIVATE_123", html);
        Assert.DoesNotContain("NOTE_PRIVATE_456", html);
        Assert.DoesNotContain("PHOTO_PRIVATE_789", html);
        Assert.DoesNotContain("IMEI_PRIVATE_987", html);
    }

    [Fact]
    public void InteractiveFailureIsVisibleWithoutPrivateObservations()
    {
        var report = new DeviceReport();
        report.Set("test.touch", "fail", "PRIVATE_VALUE", "PRIVATE_DETAIL");
        var html = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure());
        Assert.Contains("Toque", html);
        Assert.Contains("Problema", html);
        Assert.DoesNotContain("PRIVATE_", html);
    }

    [Fact]
    public void DerivedDetailsAlsoRequireOptIn()
    {
        var report = new DeviceReport();
        report.Set("grade.overall", "info", "D", "PRIVATE_GRADE");
        report.Set("health.score", "info", "60", "PRIVATE_HEALTH");
        report.Set("suggest.parts", "info", "PRIVATE_REPAIR");
        var preview = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure());
        Assert.DoesNotContain("PRIVATE_", preview);
        var optedIn = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure(Restricted: true));
        Assert.Contains("PRIVATE_GRADE", optedIn);
        Assert.Contains("PRIVATE_HEALTH", optedIn);
        Assert.Contains("PRIVATE_REPAIR", optedIn);
    }

    [Fact]
    public void SerialAndNotesRequireOptIn()
    {
        var report = new DeviceReport();
        report.Device.Serial = "SERIAL_PRIVATE_123";
        report.Notes = "NOTE_PRIVATE_456";
        var html = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure(Serial: true, Notes: true));
        Assert.Contains("SERIAL_PRIVATE_123", html);
        Assert.Contains("NOTE_PRIVATE_456", html);
    }

    [Fact]
    public void PublicChecksDoNotExposeFreeFormDetailsOrKnownIdentifiers()
    {
        var report = new DeviceReport();
        report.Device.Serial = "SERIAL_PRIVATE_123";
        report.Set("battery.health", "pass", "Good", "Contact: person@example.com");
        report.Set("battery.capacity", "pass", "SERIAL_PRIVATE_123");
        var html = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure());
        Assert.DoesNotContain("person@example.com", html);
        Assert.DoesNotContain("SERIAL_PRIVATE_123", html);
    }

    [Fact]
    public void ComparacaoAntesAgoraTambemRedigeIdentificadoresQuandoSerialDesligado()
    {
        var report = new DeviceReport();
        report.Device.Serial = "SERIAL_PRIVATE_123";
        var plan = new DeliveryPlan(
            HasPrevious: true,
            PreviousAt: new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero),
            CurrentAt: new DateTimeOffset(2026, 4, 2, 15, 30, 0, TimeSpan.Zero),
            Rows:
            [
                new DeliveryRow(
                    "delivery.row.battery",
                    "SERIAL_PRIVATE_123",
                    "cliente@example.com",
                    Improved: true,
                    Verdict: DeliveryVerdict.Verified,
                    TestKey: "battery.capacity"),
            ]);

        var html = ReportBuilder.ToClientHtml(report, new ReportBuilder.ClientDisclosure(), plan, "pt");
        var preview = ReportBuilder.BuildClientPreview(report, new ReportBuilder.ClientDisclosure(), plan, "pt");

        Assert.DoesNotContain("SERIAL_PRIVATE_123", html);
        Assert.DoesNotContain("cliente@example.com", html);
        Assert.Single(preview.ComparisonRows);
        Assert.DoesNotContain("SERIAL_PRIVATE_123", preview.ComparisonRows[0].Before);
        Assert.DoesNotContain("cliente@example.com", preview.ComparisonRows[0].Now);
    }
}
