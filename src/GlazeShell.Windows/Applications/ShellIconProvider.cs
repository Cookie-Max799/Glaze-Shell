using System.Runtime.InteropServices;
using System.Globalization;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Applications;

/// <summary>
/// Пиксельная иконка приложения для плиток dock (функция A1).
/// </summary>
/// <param name="Width">Ширина изображения в пикселях.</param>
/// <param name="Height">Высота изображения в пикселях.</param>
/// <param name="Bgra">Пиксели в формате BGRA, по строкам сверху вниз.</param>
public sealed record IconPixels(int Width, int Height, byte[] Bgra);

/// <summary>
/// Достаёт иконку элемента оболочки (приложения, файла или папки) через официальный
/// shell-интерфейс <c>IShellItemImageFactory</c> и разворачивает её в управляемый буфер BGRA.
/// Провайдер — best-effort: если иконку получить не удалось, возвращается
/// <c>null</c>, а вызывающий показывает запасную плитку с буквой.
/// </summary>
public static class ShellIconProvider
{
    private const int BytesPerPixel = 4;

    public static IconPixels? TryGetIcon(string? path, int size = 64) =>
        TryGetImage(path, size, IconFlags(size));

    public static IconPixels? TryGetApplicationIcon(string? appUserModelId, int size) =>
        string.IsNullOrWhiteSpace(appUserModelId) ? null : TryGetImage(
            @"shell:AppsFolder\" + appUserModelId, size, IconFlags(size), allowShellItem: true);

    // Keep a larger shell-cache entry instead of scaling it down and then magnifying
    // it again in the dock/overview. Do not fetch oversized artwork for small chips.
    private static uint IconFlags(int size) =>
        Shell32.SiigbfIconOnly | (size >= 48 ? Shell32.SiigbfBiggerSizeOk : Shell32.SiigbfResizeToFit);

    /// <summary>
    /// Достаёт уменьшенное изображение файла (например, обоев) через тот же shell-провайдер.
    /// Возвращает <c>null</c>, если файл недоступен или оболочка не отдала миниатюру.
    /// </summary>
    public static IconPixels? TryGetThumbnail(string? path, int size = 16) =>
        TryGetImage(path, size, Shell32.SiigbfResizeToFit);

    private static IconPixels? TryGetImage(string? path, int size, uint flags, bool allowShellItem = false)
    {
        if (size <= 0 || string.IsNullOrWhiteSpace(path) ||
            !allowShellItem && !(File.Exists(path) || Directory.Exists(path)))
        {
            return null;
        }

        nint itemPointer = 0;
        nint bitmap = 0;
        Shell32.IShellItemImageFactory? factory = null;

        try
        {
            var interfaceId = new Guid(Shell32.ShellItemImageFactoryId);
            var result = Shell32.SHCreateItemFromParsingName(path, 0, in interfaceId, out itemPointer);

            if (result != 0 || itemPointer == 0)
            {
                return null;
            }

            factory = Marshal.GetObjectForIUnknown(itemPointer) as Shell32.IShellItemImageFactory;

            if (factory is null)
            {
                return null;
            }

            var nativeSize = new Shell32.NativeSize { Width = size, Height = size };
            result = factory.GetImage(nativeSize, flags, out bitmap);

            if (result != 0 || bitmap == 0)
            {
                return null;
            }

            var pixels = ReadBitmap(bitmap);
            return pixels is not null && HasVisibleAlpha(pixels) ? pixels : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
        finally
        {
            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }

            if (itemPointer != 0)
            {
                Marshal.Release(itemPointer);
            }

            if (bitmap != 0)
            {
                _ = Gdi32.DeleteObject(bitmap);
            }

        }
    }

    public static IconPixels? TryReadExecutableIcon(string? path, int size) =>
        path is not null && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
            ? TryReadResourceIcon(path, 0, size) : null;

    public static IconPixels? TryReadResourceIcon(string? path, int index, int size = 0)
    {
        if (string.IsNullOrWhiteSpace(path) || size is < 0 or > 256) return null;
        path = Environment.ExpandEnvironmentVariables(path);
        if (!File.Exists(path)) return null;
        if (size > 0)
        {
            var frame = NativeIconFrame.Read(path, index, size);
            if (frame != 0)
            {
                try
                {
                    if (ReadIcon(frame) is { } pixels && HasVisibleAlpha(pixels)) return pixels;
                }
                finally
                {
                    _ = User32.DestroyIcon(frame);
                }
            }

            nint requested = 0;
            try
            {
                // ExtractIconEx only gives the system large/small frames (often 32/16px).
                // Ask the resource loader for the physical size that this surface needs.
                if (SHDefExtractIcon(path, index, 0, out requested, 0, (uint)size) == 0 &&
                    ReadIcon(requested) is { } pixels)
                {
                    return pixels;
                }
            }
            finally
            {
                if (requested != 0) _ = User32.DestroyIcon(requested);
            }
        }

        var count = Shell32.ExtractIconExW(path, index, out var large, out var small, 1);
        try
        {
            return count == 0 ? null : ReadIcon(large) ?? ReadIcon(small);
        }
        finally
        {
            if (large != 0) _ = User32.DestroyIcon(large);
            if (small != 0 && small != large) _ = User32.DestroyIcon(small);
        }
    }

    [DllImport("shell32.dll", EntryPoint = "SHDefExtractIconW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string path, int index, uint flags, out nint large, nint small, uint sizes);

    /// <summary>Reads the app's own current window icon without waiting on a hung application.</summary>
    public static IconPixels? TryGetWindowIcon(string? windowId)
    {
        if (windowId is null || !NativeWindowEnumerator.TryParseId(windowId, out var hwnd) || !User32.IsWindow(hwnd))
            return null;

        const uint getIcon = 0x007F;
        const uint abortIfHungOrClosed = 0x0022;
        for (var kind = 1; kind >= 0; kind--)
        {
            if (SendIconMessage(hwnd, getIcon, kind, 0, abortIfHungOrClosed, 45, out var icon) == 0)
                break;
            if (ReadIcon(icon) is { } pixels) return pixels;
        }

        // These HICONs belong to the window/class. ReadIcon copies the bitmaps;
        // it must not destroy the original icon.
        return ReadIcon(GetClassLongPtr(hwnd, -14)) ?? ReadIcon(GetClassLongPtr(hwnd, -34));
    }

    private static IconPixels? ReadIcon(nint handle)
    {
        if (handle == 0 || !User32.GetIconInfo(handle, out var icon)) return null;
        try
        {
            var pixels = ReadBitmap(icon.ColorBitmap);
            if (pixels is null || HasVisibleAlpha(pixels)) return pixels;
            var mask = ReadBitmap(icon.MaskBitmap);
            if (mask is null || mask.Width != pixels.Width || mask.Height != pixels.Height) return null;
            for (var offset = 0; offset < pixels.Bgra.Length; offset += BytesPerPixel)
                pixels.Bgra[offset + 3] = mask.Bgra[offset] == 0 ? byte.MaxValue : (byte)0;
            return HasVisibleAlpha(pixels) ? pixels : null;
        }
        finally
        {
            if (icon.ColorBitmap != 0) _ = Gdi32.DeleteObject(icon.ColorBitmap);
            if (icon.MaskBitmap != 0) _ = Gdi32.DeleteObject(icon.MaskBitmap);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern nint SendIconMessage(nint hwnd, uint message, nint wParam,
        nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW", ExactSpelling = true)]
    private static extern nint GetClassLongPtr(nint hwnd, int index);


    public static IconPixels? TryReadInternetShortcutIcon(string shortcut, int size)
    {
        var buffer = new char[2048];
        var length = GetPrivateProfileString("InternetShortcut", "IconFile", null, buffer, (uint)buffer.Length, shortcut);
        if (length == 0 || length >= buffer.Length - 1) return null;
        var path = DockIconResolver.LocalPath(new string(buffer, 0, (int)length), Path.GetDirectoryName(shortcut));
        if (path is null) return null;
        length = GetPrivateProfileString("InternetShortcut", "IconIndex", "0", buffer, (uint)buffer.Length, shortcut);
        _ = int.TryParse(buffer.AsSpan(0, (int)length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
        return TryReadResourceIcon(path, index, size) ?? TryGetIcon(path, size);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetPrivateProfileStringW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileString(string section, string key, string? defaultValue,
        [Out] char[] result, uint size, string file);

    internal static bool HasVisibleAlpha(IconPixels pixels)
    {
        for (var offset = 3; offset < pixels.Bgra.Length; offset += BytesPerPixel)
        {
            if (pixels.Bgra[offset] != 0) return true;
        }
        return false;
    }

    private static IconPixels? ReadBitmap(nint hbitmap)
    {
        var bitmap = default(Gdi32.Bitmap);
        if (hbitmap == 0 || Gdi32.GetObject(hbitmap, Marshal.SizeOf<Gdi32.Bitmap>(), ref bitmap) == 0 ||
            bitmap.Width is <= 0 or > 1024 || bitmap.Height is <= 0 or > 1024) return null;

        var dc = Gdi32.CreateDC("DISPLAY", null, null, 0);
        if (dc == 0) return null;
        try
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            var header = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize,
                Width = width,
                Height = bitmap.Height,
                Planes = 1,
                BitCount = 32,
                Compression = Gdi32.BiRgb,
            };

            var pixels = new byte[checked(width * height * BytesPerPixel)];

            if (Gdi32.GetDIBits(dc, hbitmap, 0, (uint)height, pixels, ref header, Gdi32.DibRgbColors) == 0)
            {
                return null;
            }

            // GDI отдаёт DIB снизу вверх — строки разворачиваются для WinUI, который ждёт сверху вниз.
            if (header.Height > 0)
            {
                FlipVertically(pixels, width, height);
            }

            return new IconPixels(width, height, pixels);
        }
        finally
        {
            _ = Gdi32.DeleteDC(dc);
        }
    }

    private static void FlipVertically(byte[] pixels, int width, int height)
    {
        var rowLength = width * BytesPerPixel;
        var buffer = new byte[rowLength];

        for (var row = 0; row < height / 2; row++)
        {
            var top = row * rowLength;
            var bottom = (height - 1 - row) * rowLength;

            Buffer.BlockCopy(pixels, top, buffer, 0, rowLength);
            Buffer.BlockCopy(pixels, bottom, pixels, top, rowLength);
            Buffer.BlockCopy(buffer, 0, pixels, bottom, rowLength);
        }
    }
}
