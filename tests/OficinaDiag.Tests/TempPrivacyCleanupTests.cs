using OficinaDiag.Devices;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class TempPrivacyCleanupTests
{
    [Fact]
    public void PurgeRemovesBugreportAndCrashResiduesOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), "oficinadiag-clean-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bug = Path.Combine(root, TempPrivacyCleanup.BugreportDirName);
            var crash = Path.Combine(root, TempPrivacyCleanup.CrashDirPrefix + "abc123");
            var keep = Path.Combine(root, "oficinadiag-outra-coisa");
            foreach (var dir in new[] { bug, crash, keep })
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "pii.txt"), "cliente");
            }

            TempPrivacyCleanup.PurgeStartupResidues(root);

            Assert.False(Directory.Exists(bug));
            Assert.False(Directory.Exists(crash));
            Assert.True(Directory.Exists(keep));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
