using System.Text.Json;
using GlazeShell.Core.Clock;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Persistence;

public sealed class ClockStateStore(string rootDirectory)
{
    private const int Schema = 1;
    private const int DocumentBytes = 32 * 1024;
    private const string DocumentName = "clock-tools.json";
    private readonly UserDataDirectory _directory = new(rootDirectory);

    public (ClockState State, bool ReadOnly) Load()
    {
        var document = _directory.ReadDocument(DocumentName, DocumentBytes);
        if (document.Status == DocumentReadStatus.Missing) return (ClockState.Empty, false);
        if (document.Content is not { } content) return (ClockState.Empty, true);
        try
        {
            var data = JsonSerializer.Deserialize<ClockDocument>(content, GlazeJson.Document);
            return data is { SchemaVersion: Schema, State: { } state } && state.IsValid()
                ? (state, false)
                : (ClockState.Empty, true);
        }
        catch (JsonException)
        {
            return (ClockState.Empty, true);
        }
    }

    public void Save(ClockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.IsValid()) throw new ArgumentException("Invalid clock state.", nameof(state));
        _directory.WriteDocument(DocumentName,
            JsonSerializer.Serialize(new ClockDocument(Schema, state), GlazeJson.Document), DocumentBytes);
    }

    private sealed record ClockDocument(int SchemaVersion, ClockState State);
}
