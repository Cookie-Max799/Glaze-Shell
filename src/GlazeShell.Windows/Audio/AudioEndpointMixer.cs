using System.Runtime.InteropServices;
using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Audio;

public enum AudioEndpointKind : uint
{
    NetworkDevice = 0,
    Speakers = 1,
    LineLevel = 2,
    Headphones = 3,
    Microphone = 4,
    Headset = 5,
    Handset = 6,
    Digital = 7,
    Spdif = 8,
    Display = 9,
    Unknown = 10,
}

public sealed record AudioEndpoint(string Id, string Name, AudioEndpointKind Kind)
{
    internal static string GlyphFor(AudioEndpointKind kind) => kind switch
    {
        AudioEndpointKind.Speakers => "\uE7F5",
        AudioEndpointKind.Headphones => "\uE7F6",
        AudioEndpointKind.Headset => "\uE95B",
        AudioEndpointKind.Microphone => "\uE720",
        AudioEndpointKind.Display => "\uE7F4",
        AudioEndpointKind.LineLevel or AudioEndpointKind.Digital or AudioEndpointKind.Spdif => "\uE95F",
        _ => "\uE767",
    };

    public string Glyph => GlyphFor(Kind);
}

public sealed record AudioDeviceList(IReadOnlyList<AudioEndpoint> Devices, string? DefaultId);

public static class AudioEndpointMixer
{
    internal static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    internal static readonly Guid EnumeratorInterface = typeof(IMMDeviceEnumerator).GUID;
    internal static readonly Guid EndpointVolumeInterface = typeof(IAudioEndpointVolume).GUID;
    private static readonly Guid PolicyClass = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid PolicyInterface = typeof(IAudioEndpointPolicyConfig).GUID;
    private static readonly PropertyKey FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly PropertyKey FormFactor = new(new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);
    private const uint Active = 1;
    private static long _defaultRevision;
    internal static long DefaultRevision => Interlocked.Read(ref _defaultRevision);
    internal const uint Context = Ole32.ClsctxInProcServer | Ole32.ClsctxLocalServer;

    public static AudioDeviceList List(bool input) =>
        UseEnumerator(enumerator => Enumerate(enumerator, input), new AudioDeviceList([], null));

    public static string DefaultOutputGlyph(AudioEndpointKind kind, bool muted) =>
        muted ? "\uE74F" : AudioEndpoint.GlyphFor(kind);

    public static bool TryGetLevel(AudioEndpoint target, out int percent, out bool muted)
    {
        var (success, level, isMuted) = WithVolume(target.Id, endpoint =>
        {
            if (endpoint.GetMasterVolumeLevelScalar(out var scalar) < 0 ||
                endpoint.GetMute(out var value) < 0 ||
                !float.IsFinite(scalar))
                return (false, 0, false);
            return (true, (int)Math.Round(Math.Clamp(scalar, 0, 1) * 100), value);
        }, (false, 0, false));
        percent = level;
        muted = isMuted;
        return success;
    }

    public static bool TrySetLevel(AudioEndpoint target, double percent) =>
        double.IsFinite(percent) &&
        WithVolume(target.Id, endpoint => endpoint.SetMasterVolumeLevelScalar((float)(Math.Clamp(percent, 0, 100) / 100), 0) >= 0, false);

    public static bool TrySetMuted(AudioEndpoint target, bool muted) =>
        WithVolume(target.Id, endpoint => endpoint.SetMute(muted, 0) >= 0, false);

    public static bool TrySetDefault(AudioEndpoint target, bool input)
    {
        try
        {
            return ComApartment.Run(() => TrySetDefaultOnSta(target, input));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TrySetDefaultOnSta(AudioEndpoint target, bool input)
    {
        return UseEnumerator(enumerator =>
        {
            if (!Enumerate(enumerator, input).Devices.Any(device => device.Id == target.Id))
                return false;

            IAudioEndpointPolicyConfig? policy = null;
            var flow = input ? AudioDataFlow.Capture : AudioDataFlow.Render;
            var oldConsole = DefaultId(enumerator, flow, AudioRole.Console);
            var oldMedia = DefaultId(enumerator, flow, AudioRole.Multimedia);
            bool updatedConsole = false;
            bool updatedMedia = false;
            bool done = false;
            try
            {
                policy = ShellIdentifiers.CreateInstance<IAudioEndpointPolicyConfig>(PolicyClass, PolicyInterface, Context);
                updatedConsole = oldConsole != target.Id && policy.SetDefaultEndpoint(target.Id, AudioRole.Console) >= 0;
                if (oldConsole != target.Id && !updatedConsole) return false;

                updatedMedia = oldMedia != target.Id && policy.SetDefaultEndpoint(target.Id, AudioRole.Multimedia) >= 0;
                if (oldMedia != target.Id && !updatedMedia) return false;

                done = DefaultId(enumerator, flow, AudioRole.Multimedia) == target.Id &&
                       DefaultId(enumerator, flow, AudioRole.Console) == target.Id;
                if (done) _ = Interlocked.Increment(ref _defaultRevision);
                return done;
            }
            finally
            {
                try
                {
                    if (!done && policy is not null)
                    {
                        if (updatedConsole && oldConsole is not null && DefaultId(enumerator, flow, AudioRole.Console) == target.Id)
                            _ = policy.SetDefaultEndpoint(oldConsole, AudioRole.Console);
                        if (updatedMedia && oldMedia is not null && DefaultId(enumerator, flow, AudioRole.Multimedia) == target.Id)
                            _ = policy.SetDefaultEndpoint(oldMedia, AudioRole.Multimedia);
                    }
                }
                finally
                {
                    Release(policy);
                }
            }
        }, false);
    }

    internal static AudioEndpointKind GetKind(IMMDevice device) =>
        ReadProperties(device).Kind;

    private static string? DefaultId(IMMDeviceEnumerator enumerator, AudioDataFlow flow, AudioRole role)
    {
        IMMDevice? device = null;
        try
        {
            return enumerator.GetDefaultAudioEndpoint(flow, role, out device) >= 0 &&
                   device is not null && device.GetId(out var id) >= 0 ? id : null;
        }
        finally
        {
            Release(device);
        }
    }

    private static AudioDeviceList Enumerate(IMMDeviceEnumerator enumerator, bool input)
    {
        var flow = input ? AudioDataFlow.Capture : AudioDataFlow.Render;
        var devices = new List<AudioEndpoint>();
        var defaultId = DefaultId(enumerator, flow, AudioRole.Multimedia);
        if (enumerator.EnumAudioEndpoints(flow, Active, out var collectionPointer) < 0 || collectionPointer == 0)
            return new(devices, defaultId);

        IMMDeviceCollection? collection = null;
        try
        {
            collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(collectionPointer);
            if (collection.GetCount(out var count) < 0) return new(devices, defaultId);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) < 0 || device is null ||
                        device.GetId(out var id) < 0 || string.IsNullOrEmpty(id)) continue;
                    var (name, kind) = ReadProperties(device);
                    devices.Add(new(id, string.IsNullOrWhiteSpace(name) ? "Аудиоустройство" : name, kind));
                }
                finally
                {
                    Release(device);
                }
            }
            return new(devices.OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), defaultId);
        }
        finally
        {
            Release(collection);
            _ = Marshal.Release(collectionPointer);
        }
    }

    private static (string? Name, AudioEndpointKind Kind) ReadProperties(IMMDevice device)
    {
        if (device.OpenPropertyStore(ShellIdentifiers.StgmRead, out var pointer) < 0 || pointer == 0)
            return (null, AudioEndpointKind.Unknown);

        IEndpointPropertyStore? store = null;
        try
        {
            store = (IEndpointPropertyStore)Marshal.GetObjectForIUnknown(pointer);
            var form = ReadProperty(store, FormFactor, value => value.Type == 19 && value.UInt32 <= (uint)AudioEndpointKind.Unknown
                ? (AudioEndpointKind)value.UInt32 : AudioEndpointKind.Unknown, AudioEndpointKind.Unknown);
            var name = ReadProperty(store, FriendlyName, value => value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null, null);
            return (name, form);
        }
        finally
        {
            Release(store);
            _ = Marshal.Release(pointer);
        }
    }

    private static T ReadProperty<T>(IEndpointPropertyStore store, PropertyKey key, Func<EndpointPropVariant, T> convert, T fallback)
    {
        var value = default(EndpointPropVariant);
        try
        {
            return store.GetValue(in key, ref value) >= 0 ? convert(value) : fallback;
        }
        finally
        {
            _ = PropVariantClear(ref value);
        }
    }

    private static T WithVolume<T>(string id, Func<IAudioEndpointVolume, T> operation, T fallback) =>
        UseEnumerator(enumerator =>
        {
            IMMDevice? device = null;
            object? instance = null;
            try
            {
                if (enumerator.GetDevice(id, out device) < 0 || device is null ||
                    device.GetState(out var state) < 0 || (state & Active) == 0) return fallback;
                var iid = EndpointVolumeInterface;
                return device.Activate(ref iid, Context, 0, out instance) >= 0 && instance is IAudioEndpointVolume endpoint
                    ? operation(endpoint) : fallback;
            }
            finally
            {
                Release(instance);
                Release(device);
            }
        }, fallback);

    private static T UseEnumerator<T>(Func<IMMDeviceEnumerator, T> operation, T fallback)
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = ShellIdentifiers.CreateInstance<IMMDeviceEnumerator>(EnumeratorClass, EnumeratorInterface, Context);
            return operation(enumerator);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or InvalidOperationException or NotSupportedException)
        {
            return fallback;
        }
        finally
        {
            Release(enumerator);
        }
    }

    private static void Release(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
            _ = Marshal.ReleaseComObject(instance);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref EndpointPropVariant value);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct EndpointPropVariant
{
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(8)] public uint UInt32;
    [FieldOffset(8)] public nint Pointer;
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEndpointPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(in PropertyKey key, ref EndpointPropVariant value);
}

// Windows desktop compatibility interface; public MMDevice APIs only read the default.
// Use only the known SetDefaultEndpoint slot, isolated behind a fallible Settings UI.
[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointPolicyConfig
{
    [PreserveSig] int UnusedGetMixFormat();
    [PreserveSig] int UnusedGetDeviceFormat();
    [PreserveSig] int UnusedResetDeviceFormat();
    [PreserveSig] int UnusedSetDeviceFormat();
    [PreserveSig] int UnusedGetProcessingPeriod();
    [PreserveSig] int UnusedSetProcessingPeriod();
    [PreserveSig] int UnusedGetShareMode();
    [PreserveSig] int UnusedSetShareMode();
    [PreserveSig] int UnusedGetPropertyValue();
    [PreserveSig] int UnusedSetPropertyValue();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string endpointId, AudioRole role);
}
