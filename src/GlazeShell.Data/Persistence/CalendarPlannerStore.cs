using System.Text.Json;
using GlazeShell.Core.Calendar;
using GlazeShell.Data.Serialization;

namespace GlazeShell.Data.Persistence;

public sealed record CalendarPlannerLoadResult(IReadOnlyList<PlannerEntry> Entries, string? Error = null);

public sealed class CalendarPlannerStore(string rootDirectory)
{
    public const int EntryLimit = 1000;
    private const int Schema = 1;
    private const string DocumentName = "calendar.json";
    private const int DocumentBytes = 2 * 1024 * 1024;
    private readonly UserDataDirectory _directory = new(rootDirectory);

    public CalendarPlannerLoadResult Load()
    {
        var document = _directory.ReadDocument(DocumentName, DocumentBytes);
        if (document.Status == DocumentReadStatus.Missing) return new CalendarPlannerLoadResult([]);
        if (document.Content is not { } content)
            return new CalendarPlannerLoadResult([], "Не удалось прочитать файл календаря.");

        try
        {
            var data = JsonSerializer.Deserialize<CalendarDocument>(content, GlazeJson.Document);
            return data is { SchemaVersion: Schema, Entries: { } entries } && AreValid(entries)
                ? new CalendarPlannerLoadResult(entries)
                : new CalendarPlannerLoadResult([], "Файл календаря повреждён или создан более новой версией.");
        }
        catch (JsonException)
        {
            return new CalendarPlannerLoadResult([], "Не удалось разобрать файл календаря.");
        }
    }

    public void Save(IReadOnlyList<PlannerEntry> entries)
    {
        if (!AreValid(entries)) throw new ArgumentException("Invalid calendar entries.", nameof(entries));
        _directory.WriteDocument(DocumentName, JsonSerializer.Serialize(new CalendarDocument(Schema, [.. entries]),
            GlazeJson.Document), DocumentBytes);
    }

    private static bool AreValid(IReadOnlyList<PlannerEntry> entries)
    {
        if (entries is null || entries.Count > EntryLimit) return false;
        if (entries.Count == 0) return true;

        var ids = new HashSet<Guid>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is null || !entry.IsValid() || !ids.Add(entry.Id)) return false;
        }
        return true;
    }

    private sealed record CalendarDocument(int SchemaVersion, PlannerEntry[] Entries);
}
