namespace GlazeShell.Core.Display;

public sealed class DockFolderLocation
{
    private DockFolderLocation(string path, DockFolderLocation? parent, bool returnsToGroup)
    {
        Path = path;
        Parent = parent;
        ReturnsToGroup = returnsToGroup;
    }

    public string Path { get; }
    public DockFolderLocation? Parent { get; }
    public bool ReturnsToGroup { get; }
    public bool CanGoBack => Parent is not null || ReturnsToGroup;

    public static DockFolderLocation OpenRoot(string path, bool returnsToGroup) => new(path, null, returnsToGroup);

    public DockFolderLocation OpenChild(string path) => new(path, this, returnsToGroup: false);
}
