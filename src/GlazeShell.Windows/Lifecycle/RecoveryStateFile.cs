using System.Text.Json;
using GlazeShell.Infrastructure.System;

namespace GlazeShell.Windows.Lifecycle;

internal static class RecoveryStateFile
{
    internal const int MaximumBytes = 32 * 1024;

    private static readonly JsonSerializerOptions Options = new() { MaxDepth = 12 };

    internal static T? Read<T>(string path) where T : class
    {
        var directory = GetDirectory(path);
        if (!LocalFileGuard.IsRegularDirectory(directory) || !LocalFileGuard.IsRegularFile(path)) return null;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = stream.Length;
        if (length <= 0 || length > MaximumBytes)
            throw new InvalidDataException("The Windows recovery snapshot has an invalid size.");

        var payload = new byte[(int)length];
        stream.ReadExactly(payload);
        if (stream.ReadByte() != -1) throw new InvalidDataException("The Windows recovery snapshot changed during reading.");
        ReadOnlySpan<byte> json = payload;
        if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[3..];
        return JsonSerializer.Deserialize<T>(json, Options)
            ?? throw new InvalidDataException("The Windows recovery snapshot is empty.");
    }

    internal static void SaveNew<T>(string path, T snapshot)
    {
        var directory = GetDirectory(path);
        if (!LocalFileGuard.IsRegularDirectory(directory)) Directory.CreateDirectory(directory);
        if (LocalFileGuard.IsRegularFile(path))
            throw new IOException("The Windows recovery snapshot already exists.");

        var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, Options);
        if (payload.Length > MaximumBytes)
            throw new InvalidDataException("The Windows recovery snapshot exceeds its size limit.");

        var temporary = Path.Combine(directory, $".glaze-recovery-{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: false);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal static void Delete(string path)
    {
        if (LocalFileGuard.IsRegularDirectory(GetDirectory(path)) && LocalFileGuard.IsRegularFile(path))
            File.Delete(path);
    }

    private static string GetDirectory(string path) => Path.GetDirectoryName(Path.GetFullPath(path))!;
}
