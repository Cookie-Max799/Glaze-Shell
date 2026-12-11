using System.Runtime.InteropServices;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;

namespace GlazeShell.Windows.Audio;

public readonly record struct WindowAudioState(float Volume, bool Muted, int Sessions);

public static class WindowAudioMixer
{
    public static WindowAudioState? Read(PreviewWindowIdentity window) => Visit(window, null, null);

    public static WindowAudioState? SetVolume(PreviewWindowIdentity window, float volume) =>
        float.IsFinite(volume) ? Visit(window, Math.Clamp(volume, 0, 1), null) : null;

    public static WindowAudioState? SetMute(PreviewWindowIdentity window, bool mute) => Visit(window, null, mute);

    private static WindowAudioState? Visit(PreviewWindowIdentity window, float? volume, bool? mute)
    {
        if (window.ProcessId == (uint)Environment.ProcessId || !window.Exists) return null;
        IMMDeviceEnumerator? provider = null;
        IMMDeviceCollection? collection = null;
        nint pointer = 0;
        var count = 0;
        var max = 0f;
        var allMuted = true;
        try
        {
            provider = ShellIdentifiers.CreateInstance<IMMDeviceEnumerator>(AudioEndpointMixer.EnumeratorClass,
                AudioEndpointMixer.EnumeratorInterface, AudioEndpointMixer.Context);
            if (provider.EnumAudioEndpoints(AudioDataFlow.Render, 1, out pointer) < 0 || pointer == 0) return null;
            collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(pointer);
            if (collection.GetCount(out var deviceCount) < 0) return null;
            for (uint i = 0; i < deviceCount && window.Exists; i++)
            {
                IMMDevice? device = null;
                object? manager = null;
                IWindowAudioSessionEnumerator? sessions = null;
                try
                {
                    if (collection.Item(i, out device) < 0 || device is null) continue;
                    var iid = typeof(IWindowAudioSessionManager).GUID;
                    if (device.Activate(ref iid, AudioEndpointMixer.Context, 0, out manager) < 0 ||
                        manager is not IWindowAudioSessionManager sessionManager ||
                        sessionManager.GetSessionEnumerator(out sessions) < 0 || sessions is null ||
                        sessions.GetCount(out var sessionCount) < 0) continue;

                    for (var index = 0; index < sessionCount && window.Exists; index++)
                    {
                        object? session = null;
                        try
                        {
                            if (sessions.GetSession(index, out session) < 0 ||
                                session is not IWindowAudioSessionControl control ||
                                control.GetState(out var state) < 0 || state == 2 ||
                                control.GetProcessId(out var pid) != 0 || pid != window.ProcessId ||
                                control.IsSystemSoundsSession() != 1 || session is not IWindowSimpleAudioVolume audio)
                                continue;
                            if (!window.Exists) break;
                            if (volume is { } scalar && audio.SetMasterVolume(scalar, 0) < 0) continue;
                            if (mute is { } silent && audio.SetMute(silent, 0) < 0) continue;
                            if (audio.GetMasterVolume(out var actual) < 0 || audio.GetMute(out var ignored) < 0) continue;
                            max = Math.Max(max, actual);
                            allMuted &= ignored;
                            count++;
                        }
                        finally { Release(session); }
                    }
                }
                finally
                {
                    Release(sessions);
                    Release(manager);
                    Release(device);
                }
            }
            return count > 0 && window.Exists ? new WindowAudioState(max, allMuted, count) : null;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            Release(collection);
            if (pointer != 0) _ = Marshal.Release(pointer);
            Release(provider);
        }
    }

    private static void Release(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance)) _ = Marshal.ReleaseComObject(instance);
    }
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWindowAudioSessionManager
{
    [PreserveSig] int GetAudioSessionControl(nint session, uint flags, out nint control);
    [PreserveSig] int GetSimpleAudioVolume(nint session, uint flags, out nint volume);
    [PreserveSig] int GetSessionEnumerator([MarshalAs(UnmanagedType.Interface)] out IWindowAudioSessionEnumerator enumerator);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWindowAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWindowAudioSessionControl
{
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out nint name);
    [PreserveSig] int SetDisplayName(nint name, nint context);
    [PreserveSig] int GetIconPath(out nint icon);
    [PreserveSig] int SetIconPath(nint icon, nint context);
    [PreserveSig] int GetGroupingParam(out Guid grouping);
    [PreserveSig] int SetGroupingParam(in Guid grouping, nint context);
    [PreserveSig] int RegisterAudioSessionNotification(nint callback);
    [PreserveSig] int UnregisterAudioSessionNotification(nint callback);
    [PreserveSig] int GetSessionIdentifier(out nint id);
    [PreserveSig] int GetSessionInstanceIdentifier(out nint id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWindowSimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float volume, nint context);
    [PreserveSig] int GetMasterVolume(out float volume);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}
