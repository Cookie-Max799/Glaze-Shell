using System.Runtime.InteropServices;
using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Shell;

/// <summary>Queues only recycling through Windows. There is no permanent delete fallback.</summary>
public static class ShellRecycleBin
{
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid ShellItemInterface = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private const uint SilentProgress = 0x00000004;
    private const uint NoConnectedElements = 0x00002000;
    private const uint WarnIfPermanent = 0x00004000;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint AddUndoRecord = 0x20000000;

    public static bool TryMove(nint owner, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) return true;
        // Remote and removable volumes may offer only permanent deletion.
        // Validate the entire selection before queueing anything.
        foreach (var path in paths)
        {
            if (!IsLocalFilePath(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
                throw new IOException("Этот диск не поддерживается для безопасного перемещения в корзину.");
        }
        return ComApartment.Run(() => MoveOnShellThread(owner, paths));
    }

    internal static bool IsLocalFilePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':') ||
            path.IndexOfAny(['\0', '*', '?']) >= 0)
            return false;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Length > 3;
    }

    private static bool MoveOnShellThread(nint owner, IReadOnlyList<string> paths)
    {
        var type = Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        var shellItems = new List<nint>(paths.Count);
        try
        {
            // Do not set FOF_NOCONFIRMATION, FOF_NOERRORUI, or elevation flags:
            // Windows retains its permission/error handling and never gets blanket approval.
            operation.SetOperationFlags(SilentProgress | NoConnectedElements | WarnIfPermanent | RecycleOnDelete | AddUndoRecord);
            if (owner != 0) operation.SetOwnerWindow(owner);
            foreach (var path in paths)
            {
                Marshal.ThrowExceptionForHR(Shell32.SHCreateItemFromParsingName(path, 0, in ShellItemInterface, out var item));
                if (item == 0) throw new IOException("Windows не удалось найти выбранный элемент.");
                shellItems.Add(item);
                operation.DeleteItem(item, 0);
            }
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var canceled);
            return !canceled;
        }
        finally
        {
            foreach (var item in shellItems) _ = Marshal.Release(item);
            _ = Marshal.FinalReleaseComObject(operation);
        }
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        // Unused entries preserve the native interface slots.
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(nint item, nint progressSink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
