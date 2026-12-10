using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace GlazeShell.Windows.WindowManagement;

/// <summary>Observes the Explorer CF_HDROP format over a native HWND and optionally receives copies over an explicitly enabled target.</summary>
public sealed class NativeFileDragHover : IDisposable
{
    private readonly nint _window;
    private readonly DropTarget _target;
    private bool _initialized;
    private bool _registered;

    public NativeFileDragHover(nint window, Action<bool> changed, Func<int, int, bool>? canDrop = null, Func<int, int, IReadOnlyList<string>, bool>? dropped = null, string? caption = null)
    {
        ArgumentNullException.ThrowIfNull(changed);
        _window = window;
        _target = new DropTarget(changed, canDrop, dropped, caption, window);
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
    internal struct ScreenPoint { public int X, Y; }

    [ComVisible(true), Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDropTarget
    {
        [PreserveSig] int DragEnter(IDataObject data, uint keys, ScreenPoint position, ref uint effect);
        [PreserveSig] int DragOver(uint keys, ScreenPoint position, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IDataObject data, uint keys, ScreenPoint position, ref uint effect);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class DropTarget(Action<bool> changed, Func<int, int, bool>? canDrop, Func<int, int, IReadOnlyList<string>, bool>? dropped, string? caption = null, nint window = 0) : IDropTarget
    {
        private bool _active;
        private IDataObject? _captionData;
        private bool _captionApplied;
        private bool _captionRejected;
        private bool _dragImageTried;
        private NativeDropImage? _dragImage;

        public int DragEnter(IDataObject data, uint keys, ScreenPoint position, ref uint effect)
        {
            var format = FileDropFormat();
            var isFile = false;
            try { isFile = data.QueryGetData(ref format) == 0; }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drag format check failed. {exception}");
            }

            SetActive(false);
            SetActive(isFile);
            if (isFile && !string.IsNullOrEmpty(caption)) _captionData = data;
            effect = EffectAt(position, effect);
            UpdateCaption(position, effect);
            return 0;
        }

        public int DragOver(uint keys, ScreenPoint position, ref uint effect)
        {
            effect = EffectAt(position, effect);
            UpdateCaption(position, effect);
            return 0;
        }

        public int DragLeave()
        {
            SetActive(false);
            return 0;
        }

        public int Drop(IDataObject data, uint keys, ScreenPoint position, ref uint effect)
        {
            var accepted = EffectAt(position, effect);
            effect = 0;
            try
            {
                if (accepted == 0 || dropped is null) return 0;
                var paths = ReadDropPaths(data);
                if (paths.Length > 0 && dropped(position.X, position.Y, paths)) effect = accepted;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drop failed. {exception}");
            }
            finally
            {
                if (effect != 0)
                {
                    _dragImage?.Complete(data, position);
                    _captionApplied = false;
                }
                SetActive(false);
            }
            return 0;
        }

        private uint EffectAt(ScreenPoint position, uint offered)
        {
            // The Recycle Bin target owns the file operation. Never report MOVE:
            // that could ask the drag source to delete paths a second time.
            if (!_active || (offered & 1u) == 0 || canDrop is null || dropped is null) return 0;
            try { return canDrop(position.X, position.Y) ? 1u : 0u; }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drop hit test failed. {exception}");
                return 0;
            }
        }

        private static FORMATETC FileDropFormat() => new()
        {
            cfFormat = 15, // CF_HDROP
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL,
        };

        private static string[] ReadDropPaths(IDataObject data)
        {
            var format = FileDropFormat();
            data.GetData(ref format, out var storage);
            try
            {
                if (storage.tymed != TYMED.TYMED_HGLOBAL || storage.unionmember == 0) return [];
                var count = DragQueryFileW(storage.unionmember, uint.MaxValue, null, 0);
                if (count is 0 or > 4096) return [];
                var paths = new string[count];
                for (uint index = 0; index < count; index++)
                {
                    var size = DragQueryFileW(storage.unionmember, index, null, 0);
                    if (size is 0 or > 32767) return [];
                    var name = new char[(int)size + 1];
                    if (DragQueryFileW(storage.unionmember, index, name, size + 1) != size) return [];
                    paths[index] = new string(name, 0, (int)size);
                }
                return paths;
            }
            finally { ReleaseStgMedium(ref storage); }
        }

        private void UpdateCaption(ScreenPoint position, uint effect)
        {
            if (effect == 0)
            {
                ClearCaption();
                return;
            }
            if (_captionData is null) return;
            if (!_captionApplied && !_captionRejected)
            {
                _captionApplied = NativeDropCaption.TrySet(_captionData, suppress: true);
                _captionRejected = !_captionApplied;
            }
            if (!_dragImageTried)
            {
                _dragImageTried = true;
                _dragImage = NativeDropImage.TryEnter(window, _captionData, position, effect: 0);
            }
            else
            {
                _dragImage?.Update(position, effect: 0);
            }
        }

        private void ClearCaption()
        {
            _dragImage?.Dispose();
            _dragImage = null;
            _dragImageTried = false;
            if (_captionApplied && _captionData is not null)
                _ = NativeDropCaption.TrySet(_captionData, suppress: false);
            _captionApplied = false;
        }

        public void SetActive(bool active)
        {
            if (!active)
            {
                ClearCaption();
                _captionData = null;
                _captionApplied = false;
                _captionRejected = false;
            }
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

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint drop, uint index, [Out] char[]? path, uint pathSize);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref STGMEDIUM storage);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void OleUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RegisterDragDrop(nint hwnd, [MarshalAs(UnmanagedType.Interface)] IDropTarget dropTarget);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RevokeDragDrop(nint hwnd);
}
