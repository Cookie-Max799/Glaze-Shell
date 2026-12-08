using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace GlazeShell.Windows.WindowManagement;

/// <summary>Observes the Explorer CF_HDROP format over a native HWND without accepting a drop.</summary>
public sealed class NativeFileDragHover : IDisposable
{
    private readonly nint _window;
    private readonly DropTarget _target;
    private bool _initialized;
    private bool _registered;

    public NativeFileDragHover(nint window, Action<bool> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        _window = window;
        _target = new DropTarget(changed);
        if (window == 0) return;

        _initialized = OleInitialize(0) >= 0;
        if (_initialized)
        {
            _registered = RegisterDragDrop(window, _target) >= 0;
            if (!_registered)
            {
                OleUninitialize();
                _initialized = false;
            }
        }
    }

    public bool IsRegistered => _registered;

    internal void Clear() => _target.SetActive(false);

    public void Dispose()
    {
        if (_registered)
        {
            _registered = false;
            _ = RevokeDragDrop(_window);
            _target.SetActive(false);
        }

        if (_initialized)
        {
            _initialized = false;
            OleUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [ComVisible(true), Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(IDataObject data, uint keys, ScreenPoint position, ref uint effect);
        [PreserveSig] int DragOver(uint keys, ScreenPoint position, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IDataObject data, uint keys, ScreenPoint position, ref uint effect);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DropTarget(Action<bool> changed) : IDropTarget
    {
        private bool _active;

        public int DragEnter(IDataObject data, uint keys, ScreenPoint position, ref uint effect)
        {
            effect = 0;
            var format = new FORMATETC
            {
                // Explorer's normal cross-process file-system drag payload.
                cfFormat = 15, // CF_HDROP
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL,
            };
            var isFile = false;
            try { isFile = data.QueryGetData(ref format) == 0; }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drag format check failed. {exception}");
            }

            SetActive(isFile);
            return 0;
        }

        public int DragOver(uint keys, ScreenPoint position, ref uint effect)
        {
            effect = 0;
            return 0;
        }

        public int DragLeave()
        {
            SetActive(false);
            return 0;
        }

        public int Drop(IDataObject data, uint keys, ScreenPoint position, ref uint effect)
        {
            effect = 0;
            SetActive(false);
            return 0;
        }

        public void SetActive(bool active)
        {
            if (_active == active) return;
            _active = active;
            // Do not call selection or native focus from inside an OLE callback.
            try { changed(active); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: drag hover notification failed. {exception}");
            }
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void OleUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RegisterDragDrop(nint hwnd, [MarshalAs(UnmanagedType.Interface)] IDropTarget dropTarget);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RevokeDragDrop(nint hwnd);
}
