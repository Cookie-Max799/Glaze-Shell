using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;
using Microsoft.Win32;

namespace GlazeShell.Windows.SystemStatus;

public enum WallpaperPlacement { Center, Tile, Stretch, Fit, Fill, Span }

public sealed record DesktopWallpaperAppearance(string? Path, uint Color, WallpaperPlacement Placement);

public static partial class DesktopWallpaper
{
    private static readonly Guid DesktopWallpaperClass = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");
    private const string DesktopKey = @"HKEY_CURRENT_USER\Control Panel\Desktop";
    private const int DesktopColor = 1;

    public static DesktopWallpaperAppearance ReadAppearance(PixelRect monitor)
    {
        object? instance = null;
        try
        {
            if (Type.GetTypeFromCLSID(DesktopWallpaperClass) is { } type)
                instance = Activator.CreateInstance(type);
            if (instance is IDesktopWallpaper wallpaper)
            {
                var placement = wallpaper.GetPosition(out var position) == 0 ? position : ReadLegacyPlacement();
                var color = wallpaper.GetBackgroundColor(out var background) == 0 ? background : User32.GetSysColor(DesktopColor);
                var monitorId = FindWallpaperMonitor(wallpaper, monitor);
                var result = wallpaper.GetWallpaper(monitorId, out var address);
                try
                {
                    if (result == 0)
                        return new DesktopWallpaperAppearance(Marshal.PtrToStringUni(address), color, placement);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(address);
                }
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(exception.Message);
        }
        finally
        {
            if (instance is not null) Marshal.ReleaseComObject(instance);
        }

        return new DesktopWallpaperAppearance(ReadWallpaperPath(), User32.GetSysColor(DesktopColor), ReadLegacyPlacement());
    }

    private static string? FindWallpaperMonitor(IDesktopWallpaper wallpaper, PixelRect monitor)
    {
        if (wallpaper.GetMonitorDevicePathCount(out var count) != 0) return null;
        for (uint index = 0; index < count; index++)
        {
            var result = wallpaper.GetMonitorDevicePathAt(index, out var address);
            try
            {
                if (result == 0 && Marshal.PtrToStringUni(address) is { } id &&
                    wallpaper.GetMonitorRECT(id, out var rect) == 0 &&
                    rect.Left == monitor.X && rect.Top == monitor.Y)
                    return id;
            }
            finally
            {
                Marshal.FreeCoTaskMem(address);
            }
        }
        return null;
    }

    private static WallpaperPlacement ReadLegacyPlacement()
    {
        if (Registry.GetValue(DesktopKey, "TileWallpaper", "0") as string == "1") return WallpaperPlacement.Tile;
        return (Registry.GetValue(DesktopKey, "WallpaperStyle", "") as string) switch
        {
            "0" => WallpaperPlacement.Center,
            "2" => WallpaperPlacement.Stretch,
            "6" => WallpaperPlacement.Fit,
            "22" => WallpaperPlacement.Span,
            _ => WallpaperPlacement.Fill,
        };
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, out nint wallpaper);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, out nint monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect rect);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(WallpaperPlacement position);
        [PreserveSig] int GetPosition(out WallpaperPlacement position);
    }
}
