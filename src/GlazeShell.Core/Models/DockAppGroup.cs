namespace GlazeShell.Core.Models;

public enum DockGroupSide { Left, Right }

public sealed class DockAppGroup
{
    public const int MaxApps = 48;
    public const int MaxName = 40;
    public const int MaxAppId = 1024;
    public const int MaxFolders = 8;

    public DockAppGroup(Guid id, string name, DockGroupSide side, IEnumerable<string>? appIds = null,
        IEnumerable<string>? folders = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (id == Guid.Empty || name.Length is 0 or > MaxName || name.Any(char.IsControl) || !Enum.IsDefined(side))
            throw new ArgumentException("Invalid application group.");

        Id = id;
        Name = name;
        Side = side;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AppIds = Array.AsReadOnly((appIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id) &&
            id.Length <= MaxAppId && !id.Any(char.IsControl) && seen.Add(id)).Take(MaxApps).ToArray());
        Folders = Array.AsReadOnly((folders ?? []).Where(IsFolderPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxFolders).ToArray());
    }

    public Guid Id { get; }
    public string Name { get; }
    public DockGroupSide Side { get; }
    public IReadOnlyList<string> AppIds { get; }
    public IReadOnlyList<string> Folders { get; }

    public static bool IsFolderPath(string? path) => path is { Length: > 2 and <= MaxAppId } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] is '\\' or '/') && !path.Any(char.IsControl);
}
