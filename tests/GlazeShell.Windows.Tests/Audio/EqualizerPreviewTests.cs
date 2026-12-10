using GlazeShell.Core.Models;
using GlazeShell.Windows.Audio;
using Windows.Storage;

namespace GlazeShell.Windows.Tests.Audio;

[TestClass]
public sealed class EqualizerPreviewTests
{
    [TestMethod]
    public async Task NativeAudioGraphAcceptsAllFourBandSettingsWithoutSoundPlayback()
    {
        if (AudioEndpointMixer.List(input: false).DefaultId is null)
            Assert.Inconclusive("No default Windows audio device.");

        var path = Path.Combine(Path.GetTempPath(), "glaze-eq-audio-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var stream = File.Create(path))
            using (var writer = new BinaryWriter(stream))
            {
                const int size = 9600;
                writer.Write("RIFF"u8);
                writer.Write(36 + size);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(48000);
                writer.Write(96000);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(size);
                writer.Write(new byte[size]);
            }

            var file = await StorageFile.GetFileFromPathAsync(path);
            using var preview = await EqualizerPreview.CreateAsync(file);
            var preset = new EqualizerPreset("Тест", 12, -12, 6, -6);
            preview.Update(preset, bypass: false);
            preview.Update(preset, bypass: true);
        }
        finally { File.Delete(path); }
    }
}
