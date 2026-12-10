using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace GlazeShell.App;

internal sealed class ShelfNavigationStore
{
    private readonly QuickAccessNavigationFile _file;
    private readonly string _profileName;

    public ShelfNavigationStore(string directory, string profileName)
    {
        _profileName = profileName;
        _file = new QuickAccessNavigationFile(directory, profileName);
    }

    public async Task<Uri> RestoreAsync(Uri pinned)
    {
        try
        {
            if (_file.Read() is not { } encrypted) return pinned;
            var data = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(encrypted));
            if (data.Length > 8192) return pinned;
            var decoded = CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, data);
            var prefix = _profileName + "\n";
            return decoded.StartsWith(prefix, StringComparison.Ordinal)
                ? QuickAccessSlot.GetRestorableWebsitePage(pinned, decoded[prefix.Length..]) ?? pinned
                : pinned;
        }
        catch (Exception exception) when (IsStorageFailure(exception)) { return pinned; }
    }

    public async Task SaveAsync(string address, Func<bool> isCurrent)
    {
        try
        {
            var bytes = CryptographicBuffer.ConvertStringToBinary(_profileName + "\n" + address, BinaryStringEncoding.Utf8);
            var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(bytes);
            if (isCurrent()) _file.Write(CryptographicBuffer.EncodeToBase64String(encrypted));
        }
        catch (Exception exception) when (IsStorageFailure(exception)) { }
    }

    private static bool IsStorageFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or ArgumentException or FormatException or InvalidOperationException or PersistenceException or System.Security.SecurityException
        or System.Runtime.InteropServices.COMException;
}
