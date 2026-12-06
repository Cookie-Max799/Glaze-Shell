using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Shell;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Management.Deployment;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GlazeShell.Windows.Applications;

/// <summary>One icon's recoverable sources, independent of the window currently in front.</summary>
public readonly record struct DockIconIdentity(string? AppUserModelId, string? PackageFamilyName,
    string? IconPath, int IconIndex, string? ExecutablePath, string? RunningPath);

public static class DockIconResolver
{
    public static async Task<IconPixels?> TryResolveAsync(DockIconIdentity identity, string? windowId, int size)
    {
        if (size <= 0 || size > 256) return null;
        var executable = LocalPath(identity.ExecutablePath);
        var running = LocalPath(identity.RunningPath);
        var icon = LocalPath(identity.IconPath, DirectoryOf(executable));
        var shortcut = executable is not null && Path.GetExtension(executable).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            ? IgnoreFailure(() => ShellLinkResolver.TryResolveManaged(executable)) : null;
        var shortcutIcon = LocalPath(shortcut?.IconPath, DirectoryOf(executable));
        var target = LocalPath(shortcut?.Path, DirectoryOf(executable));

        if (await TryImageFileAsync(icon, size).ConfigureAwait(false) is { } direct) return direct;
        if (await TryImageFileAsync(shortcutIcon, size).ConfigureAwait(false) is { } linkedImage) return linkedImage;
        if (await TryImageFileAsync(executable, size).ConfigureAwait(false) is { } pinnedImage) return pinnedImage;

        var explicitIcon = IgnoreFailure(() => ShellIconProvider.TryReadResourceIcon(icon, identity.IconIndex, size))
            ?? IgnoreFailure(() => ShellIconProvider.TryReadResourceIcon(shortcutIcon, shortcut?.IconIndex ?? 0, size));
        if (explicitIcon is not null) return explicitIcon;

        if (executable is not null && Path.GetExtension(executable).Equals(".url", StringComparison.OrdinalIgnoreCase) &&
            IgnoreFailure(() => ComApartment.Run(() => ShellIconProvider.TryReadInternetShortcutIcon(executable, size))) is { } web)
            return web;

        if (!string.IsNullOrWhiteSpace(identity.AppUserModelId))
        {
            var packageIcon = IgnoreFailure(() => ComApartment.Run(
                () => ShellIconProvider.TryGetApplicationIcon(identity.AppUserModelId, size)));
            if (LongestEdge(packageIcon) >= size) return packageIcon;
            var packageLogo = await TryPackageLogoAsync(identity, size).ConfigureAwait(false);
            if (PreferLarger(packageIcon, packageLogo) is { } branded) return branded;
        }

        // Real executable/target resource before the generic Shell file-type icon.
        var window = IgnoreFailure(() => ShellIconProvider.TryGetWindowIcon(windowId));
        if (LongestEdge(window) >= size) return window;

        var resource = IgnoreFailure(() => ShellIconProvider.TryReadResourceIcon(running, 0, size))
            ?? IgnoreFailure(() => ShellIconProvider.TryReadResourceIcon(target, 0, size))
            ?? IgnoreFailure(() => ShellIconProvider.TryReadResourceIcon(executable, 0, size));
        // A genuine app/window icon is preferable to a generic file-type shell image.
        return PreferLarger(window, resource)
            ?? IgnoreFailure(() => ComApartment.Run(() => ShellIconProvider.TryGetIcon(icon, size)
                ?? ShellIconProvider.TryGetIcon(running, size)
                ?? ShellIconProvider.TryGetIcon(target, size)
                ?? ShellIconProvider.TryGetIcon(executable, size)));
    }

    internal static IconPixels? PreferLarger(IconPixels? preferred, IconPixels? alternate) =>
        LongestEdge(alternate) > LongestEdge(preferred) ? alternate : preferred;

    private static int LongestEdge(IconPixels? pixels) =>
        pixels is null ? 0 : Math.Max(pixels.Width, pixels.Height);

    private static async Task<IconPixels?> TryPackageLogoAsync(DockIconIdentity identity, int size)
    {
        var family = identity.PackageFamilyName ?? identity.AppUserModelId?.Split('!', 2)[0];
        if (string.IsNullOrWhiteSpace(family) || string.IsNullOrWhiteSpace(identity.AppUserModelId)) return null;

        try
        {
            var manager = new PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty, family))
            {
                if (package.IsFramework || package.IsResourcePackage) continue;
                try
                {
                    var entries = await package.GetAppListEntriesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
                        .ConfigureAwait(false);
                    var entry = entries.FirstOrDefault(e =>
                        string.Equals(e.AppUserModelId, identity.AppUserModelId, StringComparison.OrdinalIgnoreCase));
                    if (entry is null) continue;
                    using var stream = await entry.DisplayInfo.GetLogo(new Size(size, size)).OpenReadAsync().AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    return await DecodeAsync(stream, size).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsRecoverable(exception))
                {
                    // A broken or inaccessible package must not prevent the window/path fallbacks.
                }
            }
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
        }
        return null;
    }

    private static async Task<IconPixels?> TryImageFileAsync(string? path, int size)
    {
        if (path is null || Path.GetExtension(path).ToUpperInvariant() is not
            (".PNG" or ".BMP" or ".JPG" or ".JPEG" or ".GIF" or ".TIFF" or ".WEBP"))
            return null;

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask().ConfigureAwait(false);
            using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask().ConfigureAwait(false);
            return await DecodeAsync(stream, size).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return null;
        }
    }

    private static async Task<IconPixels?> DecodeAsync(IRandomAccessStream stream, int size)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return null;
        var ratio = Math.Min(1d, size / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var width = Math.Max(1, (int)Math.Round(decoder.PixelWidth * ratio));
        var height = Math.Max(1, (int)Math.Round(decoder.PixelHeight * ratio));
        var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)
            .AsTask().ConfigureAwait(false);
        var result = new IconPixels(width, height, pixels.DetachPixelData());
        return ShellIconProvider.HasVisibleAlpha(result) ? result : null;
    }

    internal static string? LocalPath(string? value, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            if (value.Length == 0 || value.StartsWith(@"\\", StringComparison.Ordinal) ||
                value.StartsWith("//", StringComparison.Ordinal) || value.Contains("://", StringComparison.Ordinal))
                return null;
            var normalized = Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) :
                baseDirectory is not null && !Path.IsPathRooted(value) ? Path.GetFullPath(value, baseDirectory) : null;
            return normalized is { Length: >= 3 } && char.IsAsciiLetter(normalized[0]) &&
                normalized[1] == ':' && normalized[2] == Path.DirectorySeparatorChar &&
                !normalized.AsSpan(2).Contains(':') ? normalized : null;
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return null;
        }
    }

    private static string? DirectoryOf(string? path) => path is null ? null : Path.GetDirectoryName(path);

    private static T? IgnoreFailure<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception exception) when (IsRecoverable(exception)) { return null; }
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is not OutOfMemoryException and not StackOverflowException;
}
