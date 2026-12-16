using System.Drawing;
using System.Runtime.InteropServices;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using Point = GlazeShell.Windows.Win32.Point;

namespace GlazeShell.Windows.WindowManagement;

public sealed class LayeredDockArtwork : IDisposable
{
    private const int TransparentInputStyle = 0x20;
    private readonly nint _owner;
    private readonly bool _clickThrough;
    private readonly SubclassProcedure _procedure;
    private nint _window;
    private NativeFileDragHover? _fileDragHover;
    private bool _inputTransparent;
    private nint _dc;
    private nint _bitmap;
    private nint _original;
    private nint _pixels;
    private int _width;
    private int _height;
    private bool _visible;
    private bool _disposed;
    private PixelRect _bounds;

    public LayeredDockArtwork(nint owner, bool clickThrough = false)
    {
        _owner = owner;
        _clickThrough = clickThrough;
        _procedure = OnMessage;
    }

    internal nint Handle => _window;
    public event Action<int, int, uint, int>? PointerMessage;
    public event Action<bool>? FileDragHoverChanged;
    public Func<int, int, bool>? OwnsInputAt { get; set; }
    public Func<int, int, bool>? CanDropFile { get; set; }
    public Func<int, int, IReadOnlyList<string>, bool>? DropFiles { get; set; }
    public string? FileDropCaption { get; set; }

    public void SetInputTransparent(bool transparent)
    {
        if (_clickThrough || _inputTransparent == transparent) return;
        _inputTransparent = transparent;
        if (_window == 0) return;
        var style = User32.GetWindowLongPtr(_window, User32.GwlExStyle);
        var updated = transparent ? style | TransparentInputStyle : style & ~TransparentInputStyle;
        _ = User32.SetWindowLongPtr(_window, User32.GwlExStyle, updated);
    }

    public bool Present(PixelRect bounds, byte[] premultipliedBgra, byte opacity = 255, bool refreshPixels = true)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        var pixelCount = (long)bounds.Width * bounds.Height;
        if (pixelCount > premultipliedBgra.Length / 4 || !EnsureWindow(bounds)) return false;

        refreshPixels |= _bitmap == 0 || _width != bounds.Width || _height != bounds.Height;
        if (!EnsureBitmap(bounds.Width, bounds.Height)) return false;
        if (refreshPixels) Marshal.Copy(premultipliedBgra, 0, _pixels, (int)pixelCount * 4);
        return PresentBitmap(bounds, opacity);
    }

    public bool TryMove(PixelRect bounds)
    {
        if (_disposed || !_visible || _window == 0 || bounds.Width != _bounds.Width || bounds.Height != _bounds.Height)
            return false;
        if (!User32.SetWindowPos(_window, 0, bounds.X, bounds.Y, 0, 0,
                User32.SwpNoSize | User32.SwpNoZOrder | User32.SwpNoActivate | User32.SwpNoOwnerZOrder))
            return false;
        _bounds = bounds;
        return true;
    }

    public unsafe bool PresentGenie(RectangleF origin, PointF target, WindowPreviewFrame picture,
        double progress, byte opacity = 255)
    {
        var frame = new WindowGenieMotion.Frame(origin, target, progress);
        var area = frame.Bounds;
        if (area.Width <= 0 || area.Height <= 0 || opacity == 0)
        {
            Hide();
            return true;
        }
        if ((long)area.Width * area.Height > WindowGenieMotion.MaximumPixels) return false;

        var bounds = new PixelRect(area.X, area.Y, area.Width, area.Height);
        if (!EnsureWindow(bounds)) return false;
        if (_bitmap == 0 || _width < area.Width || _height < area.Height)
        {
            var width = Math.Max(Math.Max(_width, area.Width), (int)Math.Ceiling(origin.Width));
            var height = Math.Max(Math.Max(_height, area.Height), (int)Math.Ceiling(origin.Height));
            if ((long)width * height > WindowGenieMotion.MaximumPixels)
            {
                width = area.Width;
                height = area.Height;
            }
            if (!EnsureBitmap(width, height)) return false;
        }
        var pixels = new Span<byte>((void*)_pixels, checked(_width * area.Height * 4));
        if (!frame.RenderTo(pixels, _width, area, picture.Bgra, picture.Width, picture.Height)) return false;
        return PresentBitmap(bounds, opacity);
    }

    private bool EnsureWindow(PixelRect bounds)
    {
        if (_disposed) return false;
        if (_window == 0)
        {
            _window = User32.CreateWindowExW(
                (uint)(User32.WsExToolWindow | User32.WsExTopmost | User32.WsExNoActivate) | 0x0008_0000u |
                (_clickThrough || _inputTransparent ? TransparentInputStyle : 0u),
                "STATIC", string.Empty, 0x8000_0100, bounds.X, bounds.Y,
                bounds.Width, bounds.Height, _owner, 0, 0, 0);
            if (_window == 0) return false;
            if (_clickThrough)
            {
                var noFrame = Dwmapi.DwmNcrpDisabled;
                var noTransitions = 1;
                var noBorder = Dwmapi.DwmColorNone;
                _ = Dwmapi.DwmSetWindowAttribute(_window, Dwmapi.DwmwaNcRenderingPolicy, ref noFrame, sizeof(int));
                _ = Dwmapi.DwmSetWindowAttribute(_window, Dwmapi.DwmwaTransitionsForceDisabled, ref noTransitions, sizeof(int));
                _ = Dwmapi.DwmSetWindowAttribute(_window, Dwmapi.DwmwaBorderColor, ref noBorder, sizeof(int));
            }
            if (!SetWindowSubclass(_window, _procedure, 1, 0))
            {
                _ = User32.DestroyWindow(_window);
                _window = 0;
                return false;
            }
            if (FileDragHoverChanged is not null)
            {
                try { _fileDragHover = new NativeFileDragHover(_window, active => FileDragHoverChanged?.Invoke(active), CanDropFile, DropFiles, FileDropCaption); }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drag hover registration failed. {exception}");
                }
            }
        }
        return true;
    }

    private bool PresentBitmap(PixelRect bounds, byte opacity)
    {
        var destination = new Point { X = bounds.X, Y = bounds.Y };
        var source = new Point();
        var size = new Point { X = bounds.Width, Y = bounds.Height };
        var blend = new BlendFunction { SourceConstantAlpha = opacity, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(_window, 0, ref destination, ref size, _dc, ref source, 0, ref blend, 2))
            return false;

        _bounds = bounds;
        if (!_visible)
        {
            _visible = true;
            OverlayWindow.ShowWithoutActivation(_window);
        }
        return !_disposed;
    }

    private nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        const uint mouseWheel = 0x020A;
        const uint leftDown = 0x0201;
        const uint rightDown = 0x0204;
        if (message == 0x0021) return 3;
        if (message == 0x0084)
        {
            var x = unchecked((short)((long)lParam & 0xFFFF));
            var y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
            // STATIC does not provide predictable client hit testing for a
            // layered icon. Claim the painted icon explicitly, not the canvas.
            if (_clickThrough || _inputTransparent) return -1;
            if (OwnsInputAt is { } owns) return owns(x, y) ? 1 : -1;
        }
        if (message == 0x0020 && !_clickThrough && OwnsInputAt is not null &&
            ((long)lParam & 0xFFFF) == 1)
        {
            // The owned overlay has no class cursor. Set the normal cursor for
            // this surface without touching any other window or system setting.
            var arrow = LoadCursorW(0, 32512); // IDC_ARROW
            if (arrow != 0)
            {
                _ = SetCursor(arrow);
                return 1;
            }
        }        if (message is leftDown or rightDown or User32.WmLButtonUp or User32.WmRButtonUp or mouseWheel)
        {
            var x = unchecked((short)((long)lParam & 0xFFFF));
            var y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
            if (message == mouseWheel)
                PointerMessage?.Invoke(x, y, message, unchecked((short)(wParam >> 16)));
            else
                PointerMessage?.Invoke(x + _bounds.X, y + _bounds.Y, message, 0);
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void RaiseAboveWindows()
    {
        if (_visible) OverlayWindow.RaiseTopMost(_window);
    }

    public void Hide()
    {
        _visible = false;
        if (_window != 0 && User32.IsWindowVisible(_window)) OverlayWindow.HideWithoutActivation(_window);
        _fileDragHover?.Clear();
    }

    private bool EnsureBitmap(int width, int height)
    {
        if (_bitmap != 0 && width == _width && height == _height) return true;
        ReleaseBitmap();
        if (_dc == 0) _dc = Gdi32.CreateCompatibleDC(0);
        if (_dc == 0) return false;

        var header = new Gdi32.BitmapInfoHeader
        {
            Size = Gdi32.BitmapInfoHeaderSize, Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        _bitmap = CreateDIBSection(_dc, in header, 0, out _pixels, 0, 0);
        if (_bitmap == 0 || _pixels == 0)
        {
            ReleaseBitmap();
            return false;
        }

        _original = Gdi32.SelectObject(_dc, _bitmap);
        if (_original == 0 || _original == -1)
        {
            _original = 0;
            ReleaseBitmap();
            return false;
        }

        _width = width;
        _height = height;
        return true;
    }

    private void ReleaseBitmap()
    {
        if (_original != 0) _ = Gdi32.SelectObject(_dc, _original);
        if (_bitmap != 0) _ = Gdi32.DeleteObject(_bitmap);
        _original = _bitmap = _pixels = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        _fileDragHover?.Dispose();
        _fileDragHover = null;
        if (_window != 0)
        {
            _ = RemoveWindowSubclass(_window, _procedure, 1);
            _ = User32.DestroyWindow(_window);
        }
        _window = 0;
        ReleaseBitmap();
        if (_dc != 0) _ = Gdi32.DeleteDC(_dc);
        _dc = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        internal byte Operation;
        internal byte Flags;
        internal byte SourceConstantAlpha;
        internal byte AlphaFormat;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadCursorW(nint instance, nint cursor);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCursor(nint cursor);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, in Gdi32.BitmapInfoHeader info,
        uint usage, out nint bits, nint section, uint offset);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint destinationDc, ref Point destination,
        ref Point size, nint sourceDc, ref Point source, int colorKey, ref BlendFunction blend, uint flags);
}
