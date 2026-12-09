using System.Diagnostics;
using System.Security;
using System.Text.Json;
using GlazeShell.Windows.Lifecycle;
using GlazeShell.Windows.Win32;
using Microsoft.Win32;

namespace GlazeShell.Windows.Shell;

public sealed class NativeSnapUi(string snapshotPath)
{
    private const string ExplorerAdvanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private static readonly string[] Names = ["EnableSnapAssistFlyout", "EnableSnapBar", "SnapAssist"];
    private bool _suppressed;

    public void SetSuppressed(bool suppressed)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        try
        {
            if (suppressed)
            {
                if (_suppressed) return;
                using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvanced, writable: true);
                if (key is null) return;

                var saved = RecoveryStateFile.Read<int?[]>(snapshotPath);
                if (saved is null)
                {
                    var previous = Capture(key.GetValue);
                    if (previous is null) return;
                    RecoveryStateFile.SaveNew(snapshotPath, previous);
                }
                else if (saved.Length != Names.Length)
                {
                    return;
                }

                _suppressed = true;
                var changed = false;
                try
                {
                    foreach (var name in Names)
                    {
                        if (Equals(key.GetValue(name), 0)) continue;
                        key.SetValue(name, 0, RegistryValueKind.DWord);
                        changed = true;
                    }
                }
                finally
                {
                    if (changed) NotifyWindows();
                    _suppressed = changed || Names.All(name => Equals(key.GetValue(name), 0));
                }
            }
            else
            {
                _suppressed = false;
                var previous = RecoveryStateFile.Read<int?[]>(snapshotPath);
                if (previous is null || previous.Length != Names.Length) return;
                using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvanced, writable: true);
                if (key is null) return;

                var changed = false;
                try
                {
                    foreach (var (name, value) in GetRestoreChanges(previous, key.GetValue))
                    {
                        if (value is int original)
                            key.SetValue(name, original, RegistryValueKind.DWord);
                        else
                            key.DeleteValue(name, throwOnMissingValue: false);
                        changed = true;
                    }
                    RecoveryStateFile.Delete(snapshotPath);
                }
                finally
                {
                    if (changed) NotifyWindows();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            _suppressed = false;
            Trace.WriteLine($"GlazeShell.NativeSnapUi: {exception.Message}");
        }
    }

    internal static int?[]? Capture(Func<string, object?> read)
    {
        var previous = new int?[Names.Length];
        for (var index = 0; index < Names.Length; index++)
        {
            var value = read(Names[index]);
            if (value is not null and not int) return null;
            previous[index] = (int?)value;
        }
        return previous;
    }

    internal static IEnumerable<(string Name, int? Value)> GetRestoreChanges(int?[] previous, Func<string, object?> read)
    {
        for (var index = 0; index < Names.Length; index++)
            if (previous[index] != 0 && Equals(read(Names[index]), 0))
                yield return (Names[index], previous[index]);
    }

    private static void NotifyWindows() =>
        _ = User32.SendMessageTimeoutW(User32.HwndBroadcast, User32.WmSettingChange, 0, ExplorerAdvanced,
            User32.SmtoAbortIfHung, 100, out _);
}
