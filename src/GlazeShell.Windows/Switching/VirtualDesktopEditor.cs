using System.Runtime.InteropServices;

namespace GlazeShell.Windows.Switching;

internal static class VirtualDesktopEditor
{
    private static readonly Guid ShellClass = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid ManagerService = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");

    internal static IReadOnlyList<VirtualDesktopSlot>? Read() => WithManager<IReadOnlyList<VirtualDesktopSlot>?>(
        manager =>
        {
            var current = manager.GetCurrentDesktop();
            Guid currentId;
            try
            {
                currentId = current.GetId();
            }
            finally
            {
                _ = Marshal.ReleaseComObject(current);
            }

            return ReadDesktops(manager, (desktop, index) =>
            {
                var id = desktop.GetId();
                var name = ReadString(desktop.GetName());
                return new VirtualDesktopSlot(
                    string.IsNullOrWhiteSpace(name) ? $"Рабочий стол {index + 1}" : name,
                    id == currentId, id, WallpaperPath: ReadString(desktop.GetWallpaperPath()));
            });
        }, null);

    internal static bool TrySwitch(Guid id) => WithManager(manager =>
    {
        var current = manager.GetCurrentDesktop();
        try
        {
            if (current.GetId() == id)
            {
                return true;
            }
        }
        finally
        {
            _ = Marshal.ReleaseComObject(current);
        }

        var desktop = manager.FindDesktop(ref id);
        var indicator = DesktopSwitchIndicator.Hide();
        var switched = false;
        try
        {
            manager.SwitchDesktop(desktop);
            switched = true;
            return true;
        }
        finally
        {
            DesktopSwitchIndicator.Release(indicator, switched);
            _ = Marshal.ReleaseComObject(desktop);
        }
    }, false);

    internal static bool TryRename(Guid id, string name) => WithManager(manager =>
    {
        var desktop = manager.FindDesktop(ref id);
        nint text = 0;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out text));
            manager.SetDesktopName(desktop, text);
            return true;
        }
        finally
        {
            _ = WindowsDeleteString(text);
            _ = Marshal.ReleaseComObject(desktop);
        }
    }, false);

    internal static bool TryInsert(Guid anchor, bool after) => TryInsert(anchor, after, out _);

    internal static bool TryInsert(Guid anchor, bool after, out Guid created)
    {
        created = anchor == Guid.Empty ? Guid.Empty : WithManager(manager =>
        {
            if (!ReadDesktops(manager, (desktop, _) => desktop.GetId()).Contains(anchor))
                return Guid.Empty;

            var desktop = manager.CreateDesktop();
            var inserted = false;
            try
            {
                var id = desktop.GetId();
                if (id == Guid.Empty || id == anchor) return Guid.Empty;

                var order = ReadDesktops(manager, (item, _) => item.GetId());
                var from = order.IndexOf(id);
                var anchorIndex = order.IndexOf(anchor);
                if (from < 0 || anchorIndex < 0) return Guid.Empty;
                var destination = anchorIndex - (from < anchorIndex ? 1 : 0) + (after ? 1 : 0);
                if (destination != from)
                {
                    manager.MoveDesktop(desktop, destination);
                    order = ReadDesktops(manager, (item, _) => item.GetId());
                }

                from = order.IndexOf(id);
                anchorIndex = order.IndexOf(anchor);
                inserted = from >= 0 && anchorIndex >= 0 && from - anchorIndex == (after ? 1 : -1);
                return inserted ? id : Guid.Empty;
            }
            finally
            {
                if (!inserted) RollBackInsertion(manager, desktop, anchor);
                _ = Marshal.ReleaseComObject(desktop);
            }
        }, Guid.Empty);
        return created != Guid.Empty;
    }

    private static void RollBackInsertion(IDesktopManager manager, IDesktop desktop, Guid anchor)
    {
        try
        {
            var fallback = manager.FindDesktop(ref anchor);
            try
            {
                manager.RemoveDesktop(desktop, fallback);
            }
            finally
            {
                _ = Marshal.ReleaseComObject(fallback);
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.VirtualDesktop: rollback failed: {exception.Message}");
        }
    }


    internal static bool TryRemove(Guid id) => WithManager(manager =>
    {
        var ids = ReadDesktops(manager, (desktop, _) => desktop.GetId());
        var index = ids.IndexOf(id);
        if (index < 0 || ids.Count < 2)
        {
            return false;
        }

        var fallbackId = ids[index > 0 ? index - 1 : 1];
        var desktop = manager.FindDesktop(ref id);
        try
        {
            var fallback = manager.FindDesktop(ref fallbackId);
            try
            {
                manager.RemoveDesktop(desktop, fallback);
                return true;
            }
            finally
            {
                _ = Marshal.ReleaseComObject(fallback);
            }
        }
        finally
        {
            _ = Marshal.ReleaseComObject(desktop);
        }
    }, false);

    private static string? ReadString(nint value)
    {
        try
        {
            var buffer = WindowsGetStringRawBuffer(value, out var length);
            return Marshal.PtrToStringUni(buffer, checked((int)length));
        }
        finally
        {
            _ = WindowsDeleteString(value);
        }
    }

    private static List<T> ReadDesktops<T>(IDesktopManager manager, Func<IDesktop, int, T> map)
    {
        manager.GetDesktops(out var desktops);
        try
        {
            desktops.GetCount(out var count);
            var result = new List<T>(checked((int)count));
            var iid = typeof(IDesktop).GUID;
            for (var index = 0; index < count; index++)
            {
                desktops.GetAt(index, ref iid, out var value);
                try
                {
                    result.Add(map((IDesktop)value, index));
                }
                finally
                {
                    _ = Marshal.ReleaseComObject(value);
                }
            }

            return result;
        }
        finally
        {
            _ = Marshal.ReleaseComObject(desktops);
        }
    }

    internal static bool TryMoveWindow(nint hwnd, Guid id) => WithServices((manager, services) =>
    {
        var iid = typeof(IApplicationViewCollection).GUID;
        var collection = (IApplicationViewCollection)services.QueryService(ref iid, ref iid);
        IApplicationView? view = null;
        IDesktop? desktop = null;
        try
        {
            collection.GetViewForHwnd(hwnd, out view);
            if (view is null) return false;
            desktop = manager.FindDesktop(ref id);
            manager.MoveViewToDesktop(view, desktop);
            return true;
        }
        finally
        {
            if (desktop is not null) _ = Marshal.ReleaseComObject(desktop);
            if (view is not null) _ = Marshal.ReleaseComObject(view);
            _ = Marshal.ReleaseComObject(collection);
        }
    }, false);

    private static T WithManager<T>(Func<IDesktopManager, T> run, T unavailable) =>
        WithServices((manager, _) => run(manager), unavailable);

    private static T WithServices<T>(Func<IDesktopManager, IShellServices, T> run, T unavailable)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) ||
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 27000))
        {
            return unavailable;
        }

        object? shell = null;
        object? manager = null;
        try
        {
            var shellType = Type.GetTypeFromCLSID(ShellClass, throwOnError: true)!;
            shell = Activator.CreateInstance(shellType);
            if (shell is not IShellServices services)
            {
                return unavailable;
            }

            var service = ManagerService;
            var iid = typeof(IDesktopManager).GUID;
            manager = services.QueryService(ref service, ref iid);
            return manager is IDesktopManager desktops ? run(desktops, services) : unavailable;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return unavailable;
        }
        finally
        {
            if (manager is not null)
            {
                _ = Marshal.ReleaseComObject(manager);
            }

            if (shell is not null)
            {
                _ = Marshal.ReleaseComObject(shell);
            }
        }
    }

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint value);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern nint WindowsGetStringRawBuffer(nint value, out uint length);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServices
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid service, ref Guid iid);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopArray
    {
        void GetCount(out uint count);
        void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object desktop);
    }

    [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktop
    {
        void IsViewVisible();
        Guid GetId();
        nint GetName();
        nint GetWallpaperPath();
    }

    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopManager
    {
        void GetCount();
        void MoveViewToDesktop(IApplicationView view, IDesktop desktop);
        void CanViewMoveDesktops();
        IDesktop GetCurrentDesktop();
        void GetDesktops(out IDesktopArray desktops);
        void GetAdjacentDesktop();
        void SwitchDesktop(IDesktop desktop);
        void SwitchDesktopAndMoveForegroundView();
        IDesktop CreateDesktop();
        void MoveDesktop(IDesktop desktop, int index);
        void RemoveDesktop(IDesktop desktop, IDesktop fallback);
        IDesktop FindDesktop(ref Guid id);
        void GetDesktopSwitchIncludeExcludeViews();
        void SetDesktopName(IDesktop desktop, nint name);
    }

    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationViewCollection
    {
        void GetViews();
        void GetViewsByZOrder();
        void GetViewsByAppUserModelId();
        void GetViewForHwnd(nint hwnd, out IApplicationView? view);
    }

    [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationView
    {
    }
}
