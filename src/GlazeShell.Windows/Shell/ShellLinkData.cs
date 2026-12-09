using System.Globalization;
using System.Text;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Shell;

internal sealed class ShellLinkData
{
    internal const int HeaderSize = 0x4C;
    internal const int MaximumFileBytes = 2 * 1024 * 1024;

    private static readonly Encoding AnsiEncoding = ResolveAnsiEncoding();

    private const uint FlagHasLinkTargetIdList = 0x00000001;
    private const uint FlagHasLinkInfo = 0x00000002;
    private const uint FlagHasName = 0x00000004;
    private const uint FlagHasRelativePath = 0x00000008;
    private const uint FlagHasWorkingDir = 0x00000010;
    private const uint FlagHasArguments = 0x00000020;
    private const uint FlagHasIconLocation = 0x00000040;
    private const uint FlagIsUnicode = 0x00000080;
    private const uint FlagForceNoLinkInfo = 0x00000100;
    private const uint FlagPreferEnvironmentPath = 0x00020000;

    private ShellLinkData()
    {
    }

    internal uint LinkFlags { get; private init; }

    internal string? Name { get; private init; }

    internal string? RelativePath { get; private init; }

    internal string? WorkingDirectory { get; private init; }

    internal string? Arguments { get; private init; }

    internal string? IconLocation { get; private init; }

    internal int IconIndex { get; private init; }

    internal string? LocalBasePath { get; private init; }

    internal string? CommonPathSuffix { get; private init; }

    internal bool HasDarwinData { get; private init; }

    internal bool PrefersEnvironmentPath => (LinkFlags & FlagPreferEnvironmentPath) != 0;

    internal static ShellLinkData? TryRead(string path, out bool exceedsLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        exceedsLimit = false;
        byte[] bytes;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = stream.Length;
            if (length > MaximumFileBytes)
            {
                exceedsLimit = true;
                return null;
            }
            if (length < HeaderSize) return null;

            bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }

        return TryParse(bytes);
    }

    internal static ShellLinkData? TryParse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length < HeaderSize || ReadUInt32(bytes, 0) != HeaderSize)
        {
            return null;
        }

        var flags = ReadUInt32(bytes, 0x14);
        var unicode = (flags & FlagIsUnicode) != 0;
        var offset = HeaderSize;

        if ((flags & FlagHasLinkTargetIdList) != 0)
        {
            if (!TrySkipIdList(bytes, ref offset))
            {
                return null;
            }
        }

        string? localBasePath = null;
        string? commonPathSuffix = null;

        if ((flags & FlagHasLinkInfo) != 0 && (flags & FlagForceNoLinkInfo) == 0)
        {
            ReadLinkInfo(bytes, ref offset, out localBasePath, out commonPathSuffix);
        }

        string? name = null;
        string? relativePath = null;
        string? workingDirectory = null;
        string? arguments = null;
        string? iconLocation = null;

        if ((flags & FlagHasName) != 0)
        {
            name = ReadString(bytes, ref offset, unicode);
        }

        if ((flags & FlagHasRelativePath) != 0)
        {
            relativePath = ReadString(bytes, ref offset, unicode);
        }

        if ((flags & FlagHasWorkingDir) != 0)
        {
            workingDirectory = ReadString(bytes, ref offset, unicode);
        }

        if ((flags & FlagHasArguments) != 0)
        {
            arguments = ReadString(bytes, ref offset, unicode);
        }

        if ((flags & FlagHasIconLocation) != 0)
        {
            iconLocation = ReadString(bytes, ref offset, unicode);
        }

        return new ShellLinkData
        {
            LinkFlags = flags,
            Name = Clean(name),
            RelativePath = Clean(relativePath),
            WorkingDirectory = Clean(workingDirectory),
            Arguments = Clean(arguments),
            IconLocation = Clean(iconLocation),
            IconIndex = unchecked((int)ReadUInt32(bytes, 0x38)),
            LocalBasePath = Clean(localBasePath),
            CommonPathSuffix = Clean(commonPathSuffix),
            HasDarwinData = DetectDarwinData(bytes, offset),
        };
    }

    internal string? ResolveTargetPath(string? shortcutPath)
    {
        if (!string.IsNullOrWhiteSpace(LocalBasePath))
        {
            return CombineBasePath(ExpandEnvironment(LocalBasePath), CommonPathSuffix);
        }

        if (!string.IsNullOrWhiteSpace(RelativePath))
        {
            var resolved = ResolveRelative(shortcutPath, RelativePath);

            if (resolved is not null)
            {
                return resolved;
            }
        }

        if (!string.IsNullOrWhiteSpace(Name) && HasDarwinData)
        {
            return null;
        }

        return null;
    }

    private static string CombineBasePath(string basePath, string? suffix)
    {
        if (string.IsNullOrWhiteSpace(suffix))
        {
            return basePath;
        }

        var expandedSuffix = ExpandEnvironment(suffix);

        // Windows часто дублирует конец пути в суффиксе, поэтому повторное добавление пропускается.
        return basePath.EndsWith(expandedSuffix, StringComparison.OrdinalIgnoreCase)
            ? basePath
            : basePath + expandedSuffix;
    }

    internal static string ExpandEnvironment(string path)
    {
        if (path.IndexOf('%') < 0)
        {
            return path;
        }

        try
        {
            return Environment.ExpandEnvironmentVariables(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    private static string? ResolveRelative(string? shortcutPath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath))
        {
            return null;
        }

        try
        {
            var directory = Path.GetDirectoryName(shortcutPath);

            if (string.IsNullOrEmpty(directory))
            {
                return null;
            }

            var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Trim();
            return Path.GetFullPath(Path.Combine(directory, normalized));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool TrySkipIdList(byte[] bytes, ref int offset)
    {
        if (offset + 2 > bytes.Length)
        {
            return false;
        }

        var size = ReadUInt16(bytes, offset);

        // IDListSize описывает только содержимое IDList, а перед ним лежит само
        // 2-байтовое поле размера, поэтому пропустить нужно 2 + size байт.
        if (size < 2 || offset + 2 + size > bytes.Length)
        {
            return false;
        }

        offset += 2 + size;
        return true;
    }

    private static void ReadLinkInfo(
        byte[] bytes,
        ref int offset,
        out string? localBasePath,
        out string? commonPathSuffix)
    {
        localBasePath = null;
        commonPathSuffix = null;

        if (offset + 0x1C > bytes.Length)
        {
            return;
        }

        var linkInfoSize = ReadUInt32(bytes, offset);

        if (linkInfoSize < 0x1C || linkInfoSize > bytes.Length - offset)
        {
            return;
        }

        var linkInfoHeaderSize = ReadUInt32(bytes, offset + 0x04);

        // Строки LinkInfo, на которые указывают ANSI-смещения, всегда кодируются ANSI,
        // даже когда в заголовке ярлыка выставлен флаг IsUnicode: Unicode-варианты лежат
        // по отдельным смещениям (+0x1C и +0x20) и присутствуют, только если заголовок
        // LinkInfo имеет размер не меньше 0x24 (MS-SHLLINK, раздел LinkInfo).
        var localBasePathOffset = ReadUInt32(bytes, offset + 0x10);
        var commonPathSuffixOffset = ReadUInt32(bytes, offset + 0x18);

        if (linkInfoHeaderSize >= 0x24 && offset + 0x24 <= bytes.Length)
        {
            localBasePath = ReadLinkInfoString(
                bytes, offset, linkInfoSize, ReadUInt32(bytes, offset + 0x1C), unicode: true)
                ?? ReadLinkInfoString(bytes, offset, linkInfoSize, localBasePathOffset, unicode: false);

            commonPathSuffix = ReadLinkInfoString(
                bytes, offset, linkInfoSize, ReadUInt32(bytes, offset + 0x20), unicode: true)
                ?? ReadLinkInfoString(bytes, offset, linkInfoSize, commonPathSuffixOffset, unicode: false);
        }
        else
        {
            localBasePath = ReadLinkInfoString(bytes, offset, linkInfoSize, localBasePathOffset, unicode: false);
            commonPathSuffix = ReadLinkInfoString(bytes, offset, linkInfoSize, commonPathSuffixOffset, unicode: false);
        }

        offset += (int)linkInfoSize;
    }

    private static string? ReadLinkInfoString(byte[] bytes, int linkInfoOffset, uint linkInfoSize, uint stringOffset, bool unicode)
    {
        // Нулевое смещение означает отсутствие строки; строка обязана лежать внутри LinkInfo.
        if (stringOffset == 0 || stringOffset >= linkInfoSize)
        {
            return null;
        }

        var absolute = linkInfoOffset + (int)stringOffset;

        return absolute >= bytes.Length ? null : ReadString(bytes, absolute, unicode);
    }

    private static bool DetectDarwinData(byte[] bytes, int offset)
    {
        if (offset + 4 > bytes.Length)
        {
            return false;
        }

        var signature = ReadUInt32(bytes, offset);
        return signature == 0xA0000001;
    }

    /// <summary>
    /// ANSI-строки LinkInfo записаны в активной кодовой странице системы (ACP),
    /// а не в UTF-8 и не в Latin1: на русской Windows это, например, CP1251.
    /// </summary>
    private static Encoding ResolveAnsiEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    // Some installers write UTF-8 bytes in the legacy ANSI LinkInfo fields.
    // Only try that alternative for artwork lookup after the normal path fails.
    internal static string? DecodeUtf8LinkInfoFallback(string decoded)
    {
        try
        {
            var bytes = AnsiEncoding.GetBytes(decoded);
            if (!string.Equals(AnsiEncoding.GetString(bytes), decoded, StringComparison.Ordinal)) return null;
            var repaired = new UTF8Encoding(false, true).GetString(bytes);
            return string.Equals(repaired, decoded, StringComparison.Ordinal) ? null : repaired;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string? ReadString(byte[] bytes, int offset, bool unicode) =>
        unicode
            ? Encoding.Unicode.GetString(bytes, offset, FindTerminator(bytes, offset, 2) - offset)
            : AnsiEncoding.GetString(bytes, offset, FindTerminator(bytes, offset, 1) - offset);

    private static string? ReadString(byte[] bytes, ref int offset, bool unicode)
    {
        if (bytes.Length - offset < sizeof(ushort))
        {
            offset = bytes.Length;
            return null;
        }

        var characters = ReadUInt16(bytes, offset);
        offset += sizeof(ushort);
        var length = characters * (unicode ? 2 : 1);
        if (length > bytes.Length - offset)
        {
            offset = bytes.Length;
            return null;
        }

        var value = (unicode ? Encoding.Unicode : AnsiEncoding).GetString(bytes, offset, length);
        offset += length;
        return value;
    }

    private static int FindTerminator(byte[] bytes, int offset, int width)
    {
        var limit = bytes.Length - width;

        for (var index = offset; index <= limit; index += width)
        {
            if (width == 1)
            {
                if (bytes[index] == 0)
                {
                    return index;
                }
            }
            else if (bytes[index] == 0 && bytes[index + 1] == 0)
            {
                return index;
            }
        }

        return Math.Max(offset, bytes.Length - width);
    }

    private static string? Clean(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim('\0', ' ', '\t', '\r', '\n');
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));

    private static ushort ReadUInt16(byte[] bytes, int offset) => (ushort)(bytes[offset] | (bytes[offset + 1] << 8));
}
