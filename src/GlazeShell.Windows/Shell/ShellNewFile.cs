using Microsoft.Win32;

namespace GlazeShell.Windows.Shell;

public sealed record ShellNewFile(string Extension, string DisplayName, string? TemplatePath, byte[]? Content)
{
    public static IReadOnlyList<ShellNewFile> ReadRegistered()
    {
        using var classes = Registry.ClassesRoot;
        var templates = new List<ShellNewFile>();
        foreach (var extension in classes.GetSubKeyNames())
        {
            if (!extension.StartsWith('.') || extension.Length < 2 || extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                continue;

            using var fileType = classes.OpenSubKey(extension);
            var classId = fileType?.GetValue(null) as string;
            using var registration = fileType?.OpenSubKey("ShellNew")
                ?? (string.IsNullOrWhiteSpace(classId) ? null : fileType?.OpenSubKey(classId + @"\ShellNew"));
            if (registration is null) continue;

            using var description = string.IsNullOrWhiteSpace(classId) ? null : classes.OpenSubKey(classId);
            var label = description?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(label) || label.StartsWith('@')) label = $"Файл {extension}";

            var values = registration.GetValueNames();
            if (values.Contains("NullFile", StringComparer.OrdinalIgnoreCase))
            {
                templates.Add(new ShellNewFile(extension, label, null, null));
            }
            else if (registration.GetValue("FileName") is string name)
            {
                var path = Path.IsPathFullyQualified(name)
                    ? name : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew", name);
                if (File.Exists(path)) templates.Add(new ShellNewFile(extension, label, path, null));
            }
            else if (registration.GetValue("Data") is byte[] content)
            {
                templates.Add(new ShellNewFile(extension, label, null, content));
            }
        }
        return templates.OrderBy(template => template.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public void Create(string path)
    {
        if (TemplatePath is { } template)
        {
            File.Copy(template, path);
            return;
        }
        using var stream = File.Open(path, FileMode.CreateNew);
        if (Content is not null) stream.Write(Content);
    }
}
