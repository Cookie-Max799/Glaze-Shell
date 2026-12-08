using System.Runtime.InteropServices;

namespace GlazeShell.Windows.Win32;

/// <summary>
/// GDI-функции, нужные для получения пикселей иконки приложения (dock, функция A1):
/// <c>GetDIBits</c> копирует содержимое HBITMAP в управляемый буфер в формате BGRA.
/// </summary>
internal static class Gdi32
{
    internal const uint DibRgbColors = 0;
    internal const uint BiRgb = 0;

    /// <summary>Режим <see cref="CombineRgn"/>: объединение областей.</summary>
    internal const int RgnOr = 2;
    internal const int RgnAnd = 1;
    internal const int RgnDiff = 4;

    /// <summary>Размер <see cref="BitmapInfoHeader"/> (BITMAPINFOHEADER).</summary>
    internal const uint BitmapInfoHeaderSize = 40;

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint ImageSize;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    /// <summary>BITMAP: размеры и формат HBITMAP (заполняется <see cref="GetObject"/>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitCount;
        public nint Bits;
    }

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int GetObject(nint handle, int size, ref Bitmap bitmap);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern nint CreateDC(string? driverName, string? deviceName, string? output, nint initData);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool DeleteObject(nint handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int GetDIBits(
        nint hdc,
        nint bitmap,
        uint startScan,
        uint scanLines,
        byte[]? bits,
        ref BitmapInfoHeader bitmapInfoHeader,
        uint usage);

    /// <summary>Создаёт прямоугольник со скруглёнными углами для региональной маски окна.
    /// Правый и нижний края не входят в область.
    /// </summary>
    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateRoundRectRgn(
        int left,
        int top,
        int right,
        int bottom,
        int widthEllipse,
        int heightEllipse);

    /// <summary>Контекст экрана: источник пикселей для чтения фона под панелью.</summary>
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int ReleaseDC(nint hwnd, nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint rasterOperation);

    /// <summary>Копирование пикселей экрана в буфер: <c>SRCCOPY</c>.</summary>
    internal const uint SrcCopy = 0x00CC0020;

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int SetStretchBltMode(nint dc, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool StretchBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint rasterOperation);

    /// <summary>
    /// Создаёт прямоугольную область для региональной маски окна — например, нижнюю полосу,
    /// которая закрывает скруглённые нижние углы капсулы и делает нижний край прямым.
    /// Правый и нижний края не входят в область.
    /// </summary>
    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateRectRgn(
        int left,
        int top,
        int right,
        int bottom);

    /// <summary>Объединяет две области в целевую (режим <see cref="RgnOr"/>).</summary>
    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int CombineRgn(nint dest, nint src1, nint src2, int mode);
}
