using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace GlazeShell.Windows.SystemStatus;

// Native WLAN works for an unpackaged desktop app without WiFiControl. Windows location and WLAN policy still apply.
internal static class NativeWiFi
{
    private const int ConnectionAttribute = 7; // wlan_intf_opcode_current_connection
    private const uint NetworkConnected = 1;
    private const uint AccessDenied = 5;

    internal static WiFiState GetState(bool scan, CancellationToken token)
    {
        var current = WiFiStatusProvider.GetCurrentConnection();
        var error = WlanOpenHandle(2, 0, out _, out var handle);
        if (error != 0) return new(false, current.Connected, current.Name, [], ErrorText(error));
        try
        {
            error = WlanEnumInterfaces(handle, 0, out var interfaces);
            if (error != 0) return new(false, current.Connected, current.Name, [], ErrorText(error));
            try
            {
                var networks = new List<WiFiNetworkInfo>();
                var count = Math.Clamp(Marshal.ReadInt32(interfaces), 0, 64);
                uint listError = 0;
                if (scan)
                {
                    var requested = false;
                    for (var i = 0; i < count; i++)
                    {
                        var adapter = Marshal.PtrToStructure<Guid>(interfaces + 8 + i * 532);
                        var scanError = WlanScan(handle, in adapter, 0, 0, 0);
                        if (scanError == 0) requested = true;
                        else listError = scanError;
                    }
                    // WLAN scanning is asynchronous; use a bounded wait before reading the updated cache.
                    if (requested) token.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
                    token.ThrowIfCancellationRequested();
                }
                for (var i = 0; i < count; i++)
                {
                    var adapterId = Marshal.PtrToStructure<Guid>(interfaces + 8 + i * 532);
                    error = WlanGetAvailableNetworkList(handle, in adapterId, 0, 0, out var list);
                    if (error != 0)
                    {
                        listError = error;
                        continue;
                    }
                    try
                    {
                        var networkSize = Marshal.SizeOf<AvailableNetwork>();
                        var networkCount = Math.Clamp(Marshal.ReadInt32(list), 0, 2048);
                        for (var j = 0; j < networkCount; j++)
                        {
                            var raw = Marshal.PtrToStructure<AvailableNetwork>(list + 8 + j * networkSize);
                            if (raw.SsidLength is < 1 or > 32 || raw.BssType != 1) continue;
                            var bytes = raw.Ssid.AsSpan(0, (int)raw.SsidLength);
                            var name = SanitizeName(Encoding.UTF8.GetString(bytes));
                            networks.Add(new(name, (int)Math.Min(raw.Signal, 100),
                                (raw.Flags & NetworkConnected) != 0, adapterId, Convert.ToHexString(bytes),
                                string.IsNullOrEmpty(raw.Profile) ? null : raw.Profile,
                                raw.Auth, raw.Cipher, raw.Security != 0, raw.Connectable != 0));
                        }
                    }
                    finally { WlanFreeMemory(list); }
                }

                var visible = networks.GroupBy(x => (x.SsidHex, x.Authentication, x.Cipher, x.IsSecure))
                    .Select(g => g.OrderByDescending(n => n.IsConnected).ThenByDescending(n => n.CanConnect)
                        .ThenByDescending(n => n.SignalPercent).First())
                    .OrderByDescending(x => x.IsConnected).ThenByDescending(x => x.SignalPercent)
                    .ThenBy(x => x.Name, StringComparer.CurrentCulture).ToArray();
                var connected = visible.FirstOrDefault(x => x.IsConnected);
                return new(count > 0, connected.IsConnected || current.Connected,
                    connected.Name ?? current.Name, visible, visible.Length == 0 && listError != 0 ? ErrorText(listError) : null);
            }
            finally { WlanFreeMemory(interfaces); }
        }
        finally { _ = WlanCloseHandle(handle, 0); }
    }

    private static string SanitizeName(string name)
    {
        var safe = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
            safe.Append(Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Format ? "�" : rune.ToString());
        return safe.ToString();
    }

    internal static async Task<string?> ConnectAsync(WiFiNetworkInfo network, string? password, CancellationToken token)
    {
        if (!network.CanConnect) return "Для этой сети нужен профиль Windows.";
        var saved = password is null && network.ProfileName is not null;
        var profile = saved ? network.ProfileName! : $"Glaze-{Guid.NewGuid():N}";
        string? profileXml = null;
        if (!saved)
        {
            profileXml = BuildProfile(network, profile, password);
            if (profileXml is null) return "Введите пароль: 8–63 печатных символа ASCII или 64 шестнадцатеричные цифры для WPA2.";
        }
        token.ThrowIfCancellationRequested();

        var error = WlanOpenHandle(2, 0, out _, out var handle);
        if (error != 0) return ErrorText(error);
        try
        {
            var adapter = network.AdapterId;
            var parameters = new ConnectionParameters
            {
                Mode = saved ? 0 : 1,
                Profile = profileXml ?? profile,
                BssType = 1,
            };
            error = WlanConnect(handle, in adapter, in parameters, 0);
            if (error != 0) return ErrorText(error);

            return await WaitAsync(handle, network, profile, disconnecting: false, token).ConfigureAwait(false)
                ? null : "Windows не подтвердил подключение. Проверьте пароль и уровень сигнала.";
        }
        finally { _ = WlanCloseHandle(handle, 0); }
    }

    internal static async Task<string?> DisconnectAsync(WiFiNetworkInfo network, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var error = WlanOpenHandle(2, 0, out _, out var handle);
        if (error != 0) return ErrorText(error);
        try
        {
            var adapter = network.AdapterId;
            // Do not disconnect a different network if Windows roamed after the menu was opened.
            var query = CurrentNetworkMatches(handle, network, null, out var same);
            if (query != 0) return ErrorText(query);
            if (!same) return "Текущее подключение уже изменилось. Обновите список.";
            error = WlanDisconnect(handle, in adapter, 0);
            if (error != 0) return ErrorText(error);

            return await WaitAsync(handle, network, null, disconnecting: true, token).ConfigureAwait(false)
                ? null : "Windows не подтвердил отключение.";
        }
        finally { _ = WlanCloseHandle(handle, 0); }
    }

    private static async Task<bool> WaitAsync(nint handle, WiFiNetworkInfo network, string? profile,
        bool disconnecting, CancellationToken token)
    {
        var timeout = Environment.TickCount64 + (disconnecting ? 6_000 : 25_000);
        do
        {
            await Task.Delay(350, token).ConfigureAwait(false);
            var query = CurrentNetworkMatches(handle, network, profile, out var same);
            if (query == 0 && same != disconnecting) return true;
            if (disconnecting && query == 5023) return true; // ERROR_INVALID_STATE when disconnected.
            if (query == AccessDenied) return false;
        } while (Environment.TickCount64 < timeout);
        return false;
    }

    private static uint CurrentNetworkMatches(nint handle, WiFiNetworkInfo network, string? expectedProfile, out bool same)
    {
        same = false;
        var adapter = network.AdapterId;
        var error = WlanQueryInterface(handle, in adapter, ConnectionAttribute, 0, out var size, out var data, out _);
        if (error != 0) return error;
        try
        {
            // WLAN_CONNECTION_ATTRIBUTES: state, mode, profile[256], followed by WLAN_ASSOCIATION_ATTRIBUTES.
            if (size < 560 || Marshal.ReadInt32(data) != 1) return 0;
            if (expectedProfile is not null &&
                !string.Equals(ReadProfileName(data + 8), expectedProfile, StringComparison.Ordinal))
                return 0;
            const int ssidOffset = 520;
            var length = Marshal.ReadInt32(data, ssidOffset);
            if (length is < 1 or > 32) return 0;
            var bytes = new byte[length];
            Marshal.Copy(data + ssidOffset + 4, bytes, 0, bytes.Length);
            same = string.Equals(Convert.ToHexString(bytes), network.SsidHex, StringComparison.Ordinal);
            return 0;
        }
        finally { WlanFreeMemory(data); }
    }

    private static string ReadProfileName(nint data)
    {
        var value = Marshal.PtrToStringUni(data, 256) ?? string.Empty;
        var end = value.IndexOf('\0');
        return end < 0 ? value : value[..end];
    }

    internal static string? BuildProfile(WiFiNetworkInfo network, string name, string? password)
    {
        if (network.SsidHex.Length is < 2 or > 64 || network.SsidHex.Length % 2 != 0 ||
            !network.SsidHex.All(Uri.IsHexDigit)) return null;
        var secure = network.IsSecure;
        if (secure && (!network.CanEnterPassword || password is null)) return null;
        var rawKey = secure && network.Authentication == 7 && password is { Length: 64 } && password.All(Uri.IsHexDigit);
        if (secure && !rawKey && (password is not { Length: >= 8 and <= 63 } || password.Any(c => c is < ' ' or > '~')))
            return null;

        XNamespace wlan = "http://www.microsoft.com/networking/WLAN/profile/v1";
        return new XElement(wlan + "WLANProfile",
            new XElement(wlan + "name", name),
            new XElement(wlan + "SSIDConfig", new XElement(wlan + "SSID", new XElement(wlan + "hex", network.SsidHex))),
            new XElement(wlan + "connectionType", "ESS"),
            new XElement(wlan + "connectionMode", "manual"),
            new XElement(wlan + "MSM", new XElement(wlan + "security",
                new XElement(wlan + "authEncryption",
                    new XElement(wlan + "authentication", secure ? network.Authentication == 9 ? "WPA3SAE" : "WPA2PSK" : "open"),
                    new XElement(wlan + "encryption", secure ? "AES" : "none"),
                    new XElement(wlan + "useOneX", "false")),
                secure ? new XElement(wlan + "sharedKey",
                    new XElement(wlan + "keyType", rawKey ? "networkKey" : "passPhrase"),
                    new XElement(wlan + "protected", "false"),
                    new XElement(wlan + "keyMaterial", password)) : null))).ToString(SaveOptions.DisableFormatting);
    }

    private static string ErrorText(uint error) => error switch
    {
        AccessDenied => "Доступ запрещён Windows. Проверьте разрешение на определение местоположения для классических приложений.",
        1062 => "Служба автонастройки WLAN выключена.",
        1167 => "Адаптер Wi-Fi недоступен.",
        _ => $"Windows не выполнил действие Wi-Fi (код {error}).",
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AvailableNetwork
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public uint SsidLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
        public uint BssType, BssidCount, Connectable, Reason, PhyTypeCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] PhyTypes;
        public uint MorePhyTypes, Signal, Security, Auth, Cipher, Flags, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ConnectionParameters
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public nint Ssid, BssidList;
        public int BssType;
        public uint Flags;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanOpenHandle(uint version, nint reserved, out uint negotiatedVersion, out nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanCloseHandle(nint handle, nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanEnumInterfaces(nint handle, nint reserved, out nint interfaces);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanGetAvailableNetworkList(nint handle, in Guid adapter, uint flags, nint reserved, out nint networks);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern void WlanFreeMemory(nint address);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanConnect(nint handle, in Guid adapter, in ConnectionParameters parameters, nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanScan(nint handle, in Guid adapter, nint ssid, nint probeData, nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanDisconnect(nint handle, in Guid adapter, nint reserved);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wlanapi.dll", ExactSpelling = true)]
    private static extern uint WlanQueryInterface(nint handle, in Guid adapter, int opcode, nint reserved,
        out uint size, out nint data, out int valueType);
}
