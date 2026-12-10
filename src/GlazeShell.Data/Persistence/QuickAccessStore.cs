using System.Text.Json;
using GlazeShell.Core.Models;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Persistence;

public sealed class QuickAccessStore(string directory)
{
    private const string FileName = "quick-access.json";
    private const int MaxBytes = 256 * 1024;
    private readonly UserDataDirectory _directory = new(directory);

    public (QuickAccessLayout Layout, bool ReadOnly) Load()
    {
        var document = _directory.ReadDocument(FileName, MaxBytes);
        if (document.Status == DocumentReadStatus.Missing) return (new([]), false);
        if (document.Content is not { } json) return (new([]), true);
        try
        {
            var data = JsonSerializer.Deserialize<Document>(json, GlazeJson.Document);
            var layout = data switch
            {
                { Version: 2, Layout: { } latest } => latest,
                { Version: 1, Entries: { } entries } when entries.Count <= QuickAccessEntry.Limit &&
                    entries.All(entry => entry is not null && entry.IsValid()) => QuickAccessLayout.FromPreviousEntries(entries),
                _ => null,
            };
            return layout is not null && layout.IsValid() ? (layout, false) : (new([]), true);
        }
        catch (JsonException)
        {
            return (new([]), true);
        }
    }

    public void Save(QuickAccessLayout layout)
    {
        if (!layout.IsValid()) throw new ArgumentException("Invalid slots.", nameof(layout));
        _directory.WriteDocument(FileName,
            JsonSerializer.Serialize(new Document(2, layout, null), GlazeJson.Document), MaxBytes);
    }

    private sealed record Document(int Version, QuickAccessLayout? Layout, IReadOnlyList<QuickAccessEntry>? Entries);
}
