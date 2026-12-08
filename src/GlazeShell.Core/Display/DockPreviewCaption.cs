namespace GlazeShell.Core.Display;

public static class DockPreviewCaption
{
    private static readonly string[] Separators = [" - ", " – ", " — ", " | "];

    public static string? ForWindow(string title, string applicationName)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(applicationName);
        title = title.Trim();
        applicationName = applicationName.Trim();
        if (title.Length == 0 || title.Equals(applicationName, StringComparison.OrdinalIgnoreCase)) return null;

        if (applicationName.Length != 0 && title.EndsWith(applicationName, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = title.Length - applicationName.Length;
            foreach (var separator in Separators)
            {
                if (suffix > separator.Length && title.AsSpan(0, suffix).EndsWith(separator, StringComparison.Ordinal))
                    return title[..(suffix - separator.Length)].TrimEnd();
            }
        }

        return title;
    }
}
