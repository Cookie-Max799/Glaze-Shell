using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class EqualizerPresetStoreTests
{
    [TestMethod]
    public void NamedPresetsPersistAndInvalidSaveKeepsTheOriginal()
    {
        var path = Path.Combine(Path.GetTempPath(), "glaze-eq-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var preset = new EqualizerPreset("Мои наушники", 4, -2, 1, 0);
            var store = new EqualizerPresetStore(path);
            store.Save([preset]);
            Assert.AreEqual(preset, new EqualizerPresetStore(path).Load().Presets.Single());
            Assert.ThrowsExactly<ArgumentException>(() => store.Save([preset, preset with { Name = "МОИ НАУШНИКИ" }]));
            Assert.ThrowsExactly<ArgumentException>(() => store.Save([preset with { Bass = 99 }]));
            Assert.AreEqual(preset, new EqualizerPresetStore(path).Load().Presets.Single());
        }
        finally
        {
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path)) File.Delete(file);
                Directory.Delete(path);
            }
        }
    }

    [TestMethod]
    public void FilterExportHasNamedFrequenciesAndReducesClippingRisk()
    {
        var preset = new EqualizerPreset("Тест", 4, -2, 1.5, 0);
        Assert.AreEqual(-5.5, preset.GetHeadroomDb());
        Assert.IsGreaterThan(1.0, EqualizerPreset.LinearGain(6));
        Assert.IsLessThan(1.0, EqualizerPreset.LinearGain(-6));
        var exported = preset.ToEqualizerApoText();
        StringAssert.Contains(exported, "Preamp: -5.5 dB");
        StringAssert.Contains(exported, "ON PK Fc 2500 Hz Gain 1.5 dB BW Oct 1.5");
    }
}
