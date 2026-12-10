namespace GlazeShell.Data.Persistence;

public sealed class QuickAccessNavigationFile
{
    private const int MaxBytes = 24 * 1024;
    private readonly UserDataDirectory _directory;
    private readonly string _filename;

    public QuickAccessNavigationFile(string directory, string profileName)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        if (profileName.Length is < 1 or > 56 || profileName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid web profile name.", nameof(profileName));
        _directory = new UserDataDirectory(directory);
        _filename = "nav-" + profileName + ".dp";
    }

    public string? Read() => _directory.ReadDocument(_filename, MaxBytes).Content;

    public void Write(string encrypted) => _directory.WriteDocument(_filename, encrypted, MaxBytes);
}
