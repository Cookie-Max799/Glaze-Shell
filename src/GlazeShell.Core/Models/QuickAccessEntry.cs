namespace GlazeShell.Core.Models;

public sealed record QuickAccessEntry(string Name, string Target, bool IsWebsite)
{
    public const int Limit = 16;

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 && !Name.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Target) && Target.Length <= 2048 && !Target.Any(char.IsControl) &&
        (!IsWebsite || ParseWebsite(Target) is not null);

    public static Uri? ParseWebsite(string? value) =>
        value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl) &&
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var address) &&
        address.Scheme is ("https" or "http") && !string.IsNullOrEmpty(address.Host) &&
        address.UserInfo.Length == 0 ? address : null;

    public static bool IncludeRunningWindow(WindowInfo window, int ownPid, string windowsDirectory)
    {
        if (window.ProcessId <= 0 || window.ProcessId == ownPid || window.Type != WindowType.Application ||
            window.OwnerId is not null || string.IsNullOrWhiteSpace(window.Title) ||
            string.IsNullOrWhiteSpace(window.ExecutablePath))
            return false;

        var prefix = windowsDirectory.TrimEnd('\\', '/');
        if (prefix.Length == 0) return true;
        var path = window.ExecutablePath.Replace('/', '\\');
        return !path.StartsWith(prefix.Replace('/', '\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
