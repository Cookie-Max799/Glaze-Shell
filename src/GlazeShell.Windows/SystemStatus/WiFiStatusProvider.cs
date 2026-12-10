using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace GlazeShell.Windows.SystemStatus;

public readonly record struct WiFiNetworkInfo(
    string Name, int SignalPercent, bool IsConnected, Guid AdapterId,
    string SsidHex, string? ProfileName, uint Authentication, uint Cipher, bool IsSecure, bool IsConnectable)
{
    public bool CanEnterPassword => IsConnectable && IsSecure && (Authentication is 7 or 9) && Cipher == 4;
    public bool CanConnect => IsConnectable && (ProfileName is not null || !IsSecure || CanEnterPassword);
}

public readonly record struct WiFiState(
    bool HasAdapter, bool IsConnected, string? ConnectedName, IReadOnlyList<WiFiNetworkInfo> Networks,
    string? Error = null);

public static class WiFiStatusProvider
{
    public static Task<WiFiState> GetStateAsync(bool scan = false, CancellationToken cancellationToken = default) =>
        Task.Run(() => NativeWiFi.GetState(scan, cancellationToken), cancellationToken);

    public static Task<string?> ConnectAsync(WiFiNetworkInfo network, string? password, CancellationToken token) =>
        Task.Run(() => NativeWiFi.ConnectAsync(network, password, token), token);

    public static Task<string?> DisconnectAsync(WiFiNetworkInfo network, CancellationToken token) =>
        Task.Run(() => NativeWiFi.DisconnectAsync(network, token), token);

    public static (bool Connected, string? Name) GetCurrentConnection()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null || !profile.IsWlanConnectionProfile)
                profile = NetworkInformation.GetConnectionProfiles()
                    .FirstOrDefault(p => p.IsWlanConnectionProfile &&
                        p.GetNetworkConnectivityLevel() is not NetworkConnectivityLevel.None);
            if (profile is null) return (false, null);

            // A profile name need not be the same as the SSID.
            var name = profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? profile.ProfileName;
            return (profile.GetNetworkConnectivityLevel() is not NetworkConnectivityLevel.None, name);
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (false, null);
        }
    }
}
