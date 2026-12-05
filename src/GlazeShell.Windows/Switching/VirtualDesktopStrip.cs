using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Switching;

public sealed record VirtualDesktopSlot(string Name, bool IsCurrent, Guid? Id = null, bool CanEdit = true, string? WallpaperPath = null);

public sealed record DesktopWindowInfo(string Title, string? ExecutablePath, long WindowHandle = 0);

public static class VirtualDesktopStrip
{
    private static readonly VirtualDesktopSlot[] Fallback = [new("Текущий рабочий стол", true, CanEdit: false)];

    public static IReadOnlyList<VirtualDesktopSlot> Read()
    {
        if (VirtualDesktopEditor.Read() is { Count: > 0 } live)
        {
            return live;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");

            if (key is null || key.GetValue("VirtualDesktopIDs") is not byte[] ids ||
                ids.Length == 0 || ids.Length % 16 != 0)
            {
                return Fallback;
            }

            var current = key.GetValue("CurrentVirtualDesktop") is byte[] { Length: 16 } bytes
                ? new Guid(bytes)
                : Guid.Empty;
            if (current == Guid.Empty)
            {
                var foreground = User32.GetForegroundWindow();
                if (foreground != 0)
                {
                    UseWindowDesktopManager(manager =>
                    {
                        if (manager.GetWindowDesktopId(foreground, out var desktop) >= 0)
                        {
                            current = desktop;
                        }
                    });
                }
            }
            var slots = new List<VirtualDesktopSlot>(ids.Length / 16);

            for (var offset = 0; offset < ids.Length; offset += 16)
            {
                var id = new Guid(ids.AsSpan(offset, 16));
                using var desktop = key.OpenSubKey($@"Desktops\{id:B}");
                var name = desktop?.GetValue("Name") as string;
                slots.Add(new VirtualDesktopSlot(
                    string.IsNullOrWhiteSpace(name) ? $"Рабочий стол {slots.Count + 1}" : name,
                    id == current || ids.Length == 16, id, CanEdit: false, WallpaperPath: desktop?.GetValue("Wallpaper") as string));
            }

            return slots;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return Fallback;
        }
    }

    public static bool TryRemove(Guid desktop) => VirtualDesktopEditor.TryRemove(desktop);

    public static bool TrySwitch(Guid desktop) => VirtualDesktopEditor.TrySwitch(desktop);

    public static bool TryMoveWindow(nint window, Guid desktop) =>
        User32.IsWindow(window) && (VirtualDesktopEditor.TryMoveWindow(window, desktop) || PlaceWindowOnDesktop(window, desktop));

    public static bool TryTransferWindow(nint window, Guid desktop)
    {
        if (desktop == Guid.Empty || !User32.IsWindow(window)) return false;

        bool IsAtDestination(IWindowDesktopManager manager) =>
            manager.GetWindowDesktopId(window, out var actual) >= 0 && actual == desktop;

        var movedInternally = VirtualDesktopEditor.TryMoveWindow(window, desktop);
        var verified = false;
        UseWindowDesktopManager(manager =>
        {
            if (IsAtDestination(manager))
            {
                verified = true;
                return;
            }

            if (movedInternally) return;

            manager.MoveWindowToDesktop(window, ref desktop);
            verified = IsAtDestination(manager);
        });
        return verified;
    }

    public static (Guid Desktop, bool Create)? ResolveEdgeTarget(IReadOnlyList<VirtualDesktopSlot> desktops, int direction)
    {
        if (direction is not (-1 or 1)) return null;

        var current = -1;
        for (var index = 0; index < desktops.Count; index++)
        {
            if (!desktops[index].IsCurrent) continue;
            if (current >= 0) return null;
            current = index;
        }

        if (current < 0 || !desktops[current].CanEdit || desktops[current].Id is not { } anchor || anchor == Guid.Empty)
            return null;

        var adjacent = current + direction;
        if (adjacent < 0 || adjacent >= desktops.Count)
            return (anchor, true);

        var neighbor = desktops[adjacent];
        return neighbor.CanEdit && neighbor.Id is { } id && id != Guid.Empty && id != anchor ? (id, false) : null;
    }

    public static Guid? AdjacentDesktop(IReadOnlyList<VirtualDesktopSlot> desktops, int direction)
    {
        for (var index = 0; index < desktops.Count; index++)
        {
            if (!desktops[index].IsCurrent) continue;
            var adjacent = index + direction;
            return adjacent >= 0 && adjacent < desktops.Count ? desktops[adjacent].Id : null;
        }
        return null;
    }

    public static bool TryRename(Guid desktop, string name) =>
        !string.IsNullOrWhiteSpace(name) && VirtualDesktopEditor.TryRename(desktop, name.Trim());

    public static bool TryInsert(Guid desktop, bool after) => VirtualDesktopEditor.TryInsert(desktop, after);

    public static bool TryInsert(Guid desktop, bool after, out Guid created) =>
        VirtualDesktopEditor.TryInsert(desktop, after, out created);

    public static Dictionary<Guid, List<DesktopWindowInfo>> ReadWindows()
    {
        var result = new Dictionary<Guid, List<DesktopWindowInfo>>();
        UseWindowDesktopManager(manager =>
        {
            foreach (var (window, entry) in SwitchableApplicationProvider.EnumerateDesktopWindows())
            {
                if (manager.GetWindowDesktopId(window, out var desktop) < 0 || desktop == Guid.Empty)
                {
                    continue;
                }

                if (!result.TryGetValue(desktop, out var titles))
                {
                    titles = [];
                    result.Add(desktop, titles);
                }

                titles.Add(entry);
            }
        });
        return result;
    }

    public static bool PlaceWindowOnDesktop(nint window, Guid desktop)
    {
        var placed = false;
        UseWindowDesktopManager(manager =>
        {
            if (!manager.IsWindowOnCurrentVirtualDesktop(window))
            {
                manager.MoveWindowToDesktop(window, ref desktop);
            }
            placed = true;
        });
        return placed;
    }

    public static bool EnsureWindowOnCurrentDesktop(nint window)
    {
        if (Dwmapi.DwmGetWindowAttribute(window, Dwmapi.DwmwaCloaked, out var cloak, sizeof(int)) < 0 ||
            (cloak & 2) == 0) return true;
        var current = Read().FirstOrDefault(slot => slot.IsCurrent)?.Id;
        return current is { } desktop && PlaceWindowOnDesktop(window, desktop);
    }

    private static void UseWindowDesktopManager(Action<IWindowDesktopManager> run)
    {
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"));
            if (type is not null)
            {
                instance = Activator.CreateInstance(type);
            }

            if (instance is IWindowDesktopManager manager)
            {
                run(manager);
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(exception.Message);
        }
        finally
        {
            if (instance is not null)
            {
                _ = Marshal.ReleaseComObject(instance);
            }
        }
    }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWindowDesktopManager
    {
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsWindowOnCurrentVirtualDesktop(nint window);
        [PreserveSig]
        int GetWindowDesktopId(nint window, out Guid desktop);
        void MoveWindowToDesktop(nint window, ref Guid desktop);
    }
}
