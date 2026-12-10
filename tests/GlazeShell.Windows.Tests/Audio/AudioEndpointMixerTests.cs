using GlazeShell.Windows.Audio;
using GlazeShell.Windows.Interop;

namespace GlazeShell.Windows.Tests.Audio;

[TestClass]
public sealed class AudioEndpointMixerTests
{
    [TestMethod]
    public void OutputIconsDistinguishCommonPhysicalDevicesAndMute()
    {
        Assert.AreEqual("\uE7F5", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.Speakers, false));
        Assert.AreEqual("\uE7F6", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.Headphones, false));
        Assert.AreEqual("\uE95B", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.Headset, false));
        Assert.AreEqual("\uE95F", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.LineLevel, false));
        Assert.AreEqual("\uE767", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.Unknown, false));
        Assert.AreEqual("\uE74F", AudioEndpointMixer.DefaultOutputGlyph(AudioEndpointKind.Headphones, true));
    }

    [TestMethod]
    public void ReadingOutputAndInputReturnsDistinctDevicesAndBoundedLevels()
    {
        ComApartment.Run(() =>
        {
            for (var index = 0; index < 2; index++)
            {
                var before = AudioEndpointMixer.List(input: index == 1);
                Assert.IsTrue(before.Devices.All(device => !string.IsNullOrWhiteSpace(device.Id) &&
                                                          !string.IsNullOrWhiteSpace(device.Name)));
                Assert.AreEqual(before.Devices.Count, before.Devices.Select(device => device.Id).Distinct().Count());
                foreach (var endpoint in before.Devices)
                    if (AudioEndpointMixer.TryGetLevel(endpoint, out var level, out _))
                        Assert.IsTrue(level is >= 0 and <= 100);
            }
        });
    }

    [TestMethod]
    public void ReadableDefaultOutputIsEnumeratedByTheMixer()
    {
        ComApartment.Run(() =>
        {
            using var provider = new SystemVolumeProvider();
            if (!provider.TryGetVolume(out _, out _)) return;

            var snapshot = AudioEndpointMixer.List(input: false);
            Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.DefaultId), "Windows has a readable default output.");
            Assert.IsTrue(snapshot.Devices.Any(endpoint => endpoint.Id == snapshot.DefaultId),
                "The mixer must list the active default output.");
        });
    }

    [TestMethod]
    public void SelectingANonexistentEndpointFailsClosed()
    {
        ComApartment.Run(() =>
        {
            var nonexistent = new AudioEndpoint(Guid.NewGuid().ToString(), "Несуществующее устройство", AudioEndpointKind.Unknown);
            Assert.IsFalse(AudioEndpointMixer.TrySetDefault(nonexistent, input: false));
            Assert.IsFalse(AudioEndpointMixer.TrySetDefault(nonexistent, input: true));
        });
    }
}
