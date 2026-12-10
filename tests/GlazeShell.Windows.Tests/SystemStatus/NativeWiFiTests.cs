using System.Xml.Linq;
using GlazeShell.Windows.SystemStatus;

namespace GlazeShell.Windows.Tests.SystemStatus;

[TestClass]
public sealed class NativeWiFiTests
{
    private static WiFiNetworkInfo Personal(uint auth = 7) =>
        new("Café & Wi-Fi", 80, false, Guid.Empty, "436166C3A920262057692D4669", null, auth, 4, true, true);

    [TestMethod]
    public void PersonalProfilePreservesSsidBytesAndEscapesPassword()
    {
        const string password = "test <&> WPA";
        var profile = XDocument.Parse(NativeWiFi.BuildProfile(Personal(), "temporary", password)!);
        XNamespace wlan = "http://www.microsoft.com/networking/WLAN/profile/v1";
        Assert.AreEqual(Personal().SsidHex, profile.Descendants(wlan + "hex").Single().Value);
        Assert.AreEqual(password, profile.Descendants(wlan + "keyMaterial").Single().Value);
        Assert.AreEqual("WPA2PSK", profile.Descendants(wlan + "authentication").Single().Value);
        Assert.AreEqual("manual", profile.Descendants(wlan + "connectionMode").Single().Value);
    }

    [TestMethod]
    public void OpenProfileDoesNotContainCredentials()
    {
        var open = Personal() with { IsSecure = false, Authentication = 1, Cipher = 0 };
        var xml = NativeWiFi.BuildProfile(open, "temporary", "Unused password");
        Assert.IsNotNull(xml);
        Assert.IsFalse(xml.Contains("keyMaterial", StringComparison.Ordinal));
        Assert.IsFalse(xml.Contains("Unused password", StringComparison.Ordinal));
    }

    [TestMethod]
    public void RefusesInvalidOrUnsupportedCredentialsWithoutCreatingProfile()
    {
        Assert.IsNull(NativeWiFi.BuildProfile(Personal(), "temporary", "short"));
        Assert.IsNull(NativeWiFi.BuildProfile(Personal(6), "temporary", "valid length"));
        Assert.IsNull(NativeWiFi.BuildProfile(Personal() with { SsidHex = "43<" }, "temporary", "valid length"));
        Assert.IsNull(NativeWiFi.BuildProfile(Personal(9), "temporary", new string('A', 64)));
        Assert.IsNotNull(NativeWiFi.BuildProfile(Personal(), "temporary", new string('A', 64)));
    }
}
