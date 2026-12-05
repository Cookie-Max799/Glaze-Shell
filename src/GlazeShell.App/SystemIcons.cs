using GlazeShell.Core.Applications;

namespace GlazeShell.App;

internal static class SystemIcons
{
    private static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static Uri? TryGetUri(string? pathOrAlias) =>
        SystemIconCatalog.Resolve(pathOrAlias, WindowsDirectory) is { } icon
            ? new Uri($"ms-appx:///Assets/SystemIcons/{icon}.svg")
            : null;
}