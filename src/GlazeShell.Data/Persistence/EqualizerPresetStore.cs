using System.Text.Json;
using GlazeShell.Core.Models;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Persistence;

public sealed class EqualizerPresetStore(string directory)
{
    private readonly UserDataDirectory _directory = new(directory);
    private const string Name = "equalizer-presets.json";
    private const int MaxBytes = 32 * 1024;

    public (IReadOnlyList<EqualizerPreset> Presets, bool CanWrite) Load()
    {
        var result = _directory.ReadDocument(Name, MaxBytes);
        if (result.Status == DocumentReadStatus.Missing) return ([], true);
        if (result.Content is not { } json) return ([], false);
        try
        {
            var data = JsonSerializer.Deserialize<Document>(json, GlazeJson.Document);
            return data is { Version: 1, Presets: { } presets } && IsValid(presets)
                ? (presets, true) : ([], false);
        }
        catch (JsonException)
        {
            return ([], false);
        }
    }

    public void Save(IReadOnlyList<EqualizerPreset> presets)
    {
        if (!IsValid(presets)) throw new ArgumentException("Invalid equalizer presets.", nameof(presets));
        _directory.WriteDocument(Name,
            JsonSerializer.Serialize(new Document(1, [.. presets]), GlazeJson.Document), MaxBytes);
    }

    private static bool IsValid(IReadOnlyList<EqualizerPreset> presets) =>
        presets.Count <= EqualizerPreset.Limit && presets.All(preset => preset is not null && preset.IsValid()) &&
        presets.Select(preset => preset.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == presets.Count;

    private sealed record Document(int Version, EqualizerPreset[] Presets);
}
