namespace GlazeShell.Infrastructure.System;

public static class LocalFileGuard
{
    public static bool IsRegularFile(string path) => Check(path, directory: false);

    public static bool IsRegularDirectory(string path) => Check(path, directory: true);

    private static bool Check(string path, bool directory)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
            attributes.HasFlag(FileAttributes.Directory) != directory)
        {
            throw new IOException("The application storage entry is not a regular file or directory.");
        }

        return true;
    }
}
