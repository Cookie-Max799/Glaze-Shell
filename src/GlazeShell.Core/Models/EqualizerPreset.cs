using System.Globalization;
using System.Text;

namespace GlazeShell.Core.Models;

public sealed record EqualizerPreset(string Name, double Bass, double LowMid, double Presence, double Air)
{
    public const int Limit = 32;
    public const int NameLimit = 48;
    public const double MinGain = -12;
    public const double MaxGain = 12;
    public const double BandwidthOctaves = 1.5;
    public static ReadOnlySpan<int> Frequencies => [110, 500, 2500, 9000];

    public double[] GetGains() => [Bass, LowMid, Presence, Air];

    public bool IsValid() => !string.IsNullOrWhiteSpace(Name) && Name.Length <= NameLimit &&
        !Name.Any(char.IsControl) && GetGains().All(value => value >= MinGain && value <= MaxGain);

    public double GetHeadroomDb() => -GetGains().Sum(gain => Math.Max(0, gain));

    public static double LinearGain(double decibels) => Math.Pow(10, decibels / 20);

    public string ToEqualizerApoText()
    {
        if (!IsValid()) throw new InvalidOperationException("Invalid equalizer preset.");
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Preamp: {GetHeadroomDb():0.0} dB");
        var gains = GetGains();
        for (var i = 0; i < gains.Length; i++)
            text.AppendLine(CultureInfo.InvariantCulture,
                $"Filter {i + 1}: ON PK Fc {Frequencies[i]} Hz Gain {gains[i]:0.0} dB BW Oct {BandwidthOctaves:0.0}");
        return text.ToString();
    }
}
