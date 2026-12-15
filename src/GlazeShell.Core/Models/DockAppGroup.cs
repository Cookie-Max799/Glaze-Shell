namespace GlazeShell.Core.Models;

public enum DockGroupSide { Left, Right }

public sealed class DockAppGroup
{
    private const string FilePrefix = "desktop-file:";
    private const string ShortcutPrefix = "desktop-shortcut:";

    public static string? ShortcutId(string? path) => IsFolderPath(path) && path!.Length <= MaxAppId - ShortcutPrefix.Length &&
        (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        ? ShortcutPrefix + path : null;

    public static string? ShortcutPath(string id)
    {
        if (!id.StartsWith(ShortcutPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var path = id[ShortcutPrefix.Length..];
        return ShortcutId(path) is not null ? path : null;
    }

    public static string? LocalEntryId(string? path) => ShortcutId(path) ??
        (IsFolderPath(path) && path!.Length <= MaxAppId - FilePrefix.Length ? FilePrefix + path : null);

    public static string? LocalEntryPath(string id)
    {
        if (ShortcutPath(id) is { } shortcut) return shortcut;
        if (!id.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var path = id[FilePrefix.Length..];
        return IsFolderPath(path) ? path : null;
    }

    public static string LocalEntryLabel(string path) =>
        ShortcutId(path) is not null ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);

    public const int MaxApps = 48;
    public const int MaxName = 40;
    public const int MaxAppId = 1024;
    public const int MaxFolders = 8;

    public DockAppGroup(Guid id, string name, DockGroupSide side, IEnumerable<string>? appIds = null,
        IEnumerable<string>? folders = null, bool openFolderDirectly = false)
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
        OpenFolderDirectly = openFolderDirectly && AppIds.Count == 0 && Folders.Count == 1;
    }

    public Guid Id { get; }
    public string Name { get; }
    public DockGroupSide Side { get; }
    public IReadOnlyList<string> AppIds { get; }
    public IReadOnlyList<string> Folders { get; }
    public bool OpenFolderDirectly { get; }

    public static bool IsFolderPath(string? path) => path is { Length: > 2 and <= MaxAppId } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] is '\\' or '/') && !path.Any(char.IsControl);
}
