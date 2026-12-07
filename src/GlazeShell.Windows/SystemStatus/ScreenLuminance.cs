using GlazeShell.Core.Theming;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.SystemStatus;

/// <summary>
/// Средняя яркость того, что видно за стеклянной панелью. Панели Glaze Shell действительно
/// прозрачные, и подпись на них читается только тогда, когда её цвет противоположен фону.
/// Фоном считается не рабочий стол сам по себе, а то, что реально оказалось под панелью:
/// обои, окно приложения, браузер — что угодно.
/// </summary>
/// <remarks>
/// Пиксели читаются с экрана только по запросу и небольшим шагом: панель занимает узкую
/// полосу или небольшой popover, поэтому достаточно нескольких десятков отсчётов. Значение
/// не кэшируется: содержимое под панелью меняется при каждом переключении окна.
/// </remarks>
public static class ScreenLuminance
{
    public static double? Read(int x, int y, int width, int height) =>
        Sample(x, y, width, height)?.Average.RelativeLuminance;

    public static GlassBackdrop? Sample(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        nint screen = 0;
        nint memory = 0;
        nint bitmap = 0;
        nint previous = 0;

        try
        {
            var sampleWidth = Math.Clamp(width / 12, Math.Min(width, 4), 64);
            var sampleHeight = Math.Clamp(height / 12, Math.Min(height, 4), 48);

            screen = Gdi32.GetDC(0);

            if (screen == 0)
            {
                return null;
            }

            memory = Gdi32.CreateCompatibleDC(screen);
            bitmap = Gdi32.CreateCompatibleBitmap(screen, sampleWidth, sampleHeight);

            if (memory == 0 || bitmap == 0)
            {
                return null;
            }

            previous = Gdi32.SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) return null;

            const int halftone = 4;
            _ = Gdi32.SetStretchBltMode(memory, halftone);
            _ = Gdi32.SetBrushOrgEx(memory, 0, 0, 0);
            if (!Gdi32.StretchBlt(memory, 0, 0, sampleWidth, sampleHeight, screen, x, y, width, height, Gdi32.SrcCopy))
            {
                return null;
            }

            var header = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize,
                Width = sampleWidth,

                // Отрицательная высота — строки сверху вниз, как в изображении.
                Height = -sampleHeight,
                Planes = 1,
                BitCount = 32,
                Compression = Gdi32.BiRgb,
            };

            _ = Gdi32.SelectObject(memory, previous);
            previous = 0;
            var pixels = new byte[sampleWidth * sampleHeight * 4];

            if (Gdi32.GetDIBits(memory, bitmap, 0, (uint)sampleHeight, pixels, ref header, Gdi32.DibRgbColors) != sampleHeight)
            {
                return null;
            }

            return GlassBackdrop.FromBgra(pixels);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
        finally
        {
            if (memory != 0 && previous != 0 && previous != -1)
            {
                _ = Gdi32.SelectObject(memory, previous);
            }

            if (bitmap != 0)
            {
                _ = Gdi32.DeleteObject(bitmap);
            }

            if (memory != 0)
            {
                _ = Gdi32.DeleteDC(memory);
            }

            if (screen != 0)
            {
                _ = Gdi32.ReleaseDC(0, screen);
            }
        }
    }
}
