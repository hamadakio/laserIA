using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using Xunit;

namespace LaserIA.Tests;

public sealed class MaterialMemoryTests
{
    [Fact]
    public void MaterialLibrary_SearchAndFeedbackLearning_ShouldPersistAndAdjust()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var lib = new MaterialLibraryService(tmpDir);
            var mdf = lib.Search("acrilico preto").FirstOrDefault();
            Assert.NotNull(mdf);
            int initialPower = mdf!.EngraveMaxPowerPct;

            var (entry, updated) = lib.RecordFeedback(mdf.Name, "Engrave", FeedbackOutcome.TooLight, 3000, initialPower, 1, "Ficou fraco", autoAdjustPreset: true);
            Assert.NotNull(updated);
            Assert.True(updated!.EngraveMaxPowerPct > initialPower);
            Assert.Equal(FeedbackOutcome.TooLight, entry.Outcome);

            // Reload from disk and verify persistence
            var lib2 = new MaterialLibraryService(tmpDir);
            var reloaded = lib2.Search(mdf.Name).First();
            Assert.Equal(updated.EngraveMaxPowerPct, reloaded.EngraveMaxPowerPct);
            Assert.Single(lib2.GetRecentHistory(10));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void SecretStore_ShouldRoundTripApiKey()
    {
        const string fakeKey = "AIzaSyFakeSecretTestKey123456";
        var protectedStr = SecretStore.Protect(fakeKey);
        Assert.NotEqual(fakeKey, protectedStr);
        Assert.Equal(fakeKey, SecretStore.Unprotect(protectedStr));
    }
}
