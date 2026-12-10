using System.Security.Cryptography;
using System.Text;

namespace GlazeShell.Core.Models;

public sealed record QuickAccessSlot(int Number, QuickAccessEntry Entry, string? ExecutablePath = null, string? WindowTitle = null, Guid? WebsiteSessionId = null, bool? SaveWebsiteSession = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RemembersWebsite => Entry is { IsWebsite: true } && SaveWebsiteSession is not false;

    public bool IsValid() => Number is >= 1 and <= QuickAccessEntry.Limit && Entry is not null && Entry.IsValid() &&
        ValidMetadata(ExecutablePath) && ValidMetadata(WindowTitle) &&
        (Entry.IsWebsite ? ExecutablePath is null && WindowTitle is null && WebsiteSessionId != Guid.Empty : WebsiteSessionId is null && SaveWebsiteSession is null);

    public static Uri? GetRestorableWebsitePage(Uri pinned, string? candidate)
    {
        if (QuickAccessEntry.ParseWebsite(candidate) is not { } page ||
            pinned.Scheme != Uri.UriSchemeHttps || page.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(pinned.IdnHost, page.IdnHost, StringComparison.OrdinalIgnoreCase) || pinned.Port != page.Port ||
            page.Query.Length != 0 || page.Fragment.Length != 0)
            return null;
        return page;
    }

    public string? GetWebsiteProfileName()
    {
        if (!IsValid() || !Entry.IsWebsite) return null;
        var identity = WebsiteSessionId is { } id
            ? "pin-" + id.ToString("N")
            : "legacy-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Entry.Target)).AsSpan(0, 20)).ToLowerInvariant();
        return FormattableString.Invariant($"slot-{Number}-{identity}");
    }

    public bool Matches(WindowInfo window) =>
        ExecutablePath is not null && string.Equals(ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
        (WindowTitle is null || string.Equals(WindowTitle, window.Title, StringComparison.Ordinal));

    private static bool ValidMetadata(string? value) => value is null || value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl);
}

public sealed record QuickAccessLayout(IReadOnlyList<QuickAccessSlot> Slots, int? SelectedSlot = null)
{
    public bool IsValid() => Slots is not null && Slots.Count <= QuickAccessEntry.Limit &&
        Slots.All(slot => slot is not null && slot.IsValid()) &&
        Slots.Select(slot => slot.Number).Distinct().Count() == Slots.Count &&
        (SelectedSlot is null || Slots.Any(slot => slot.Number == SelectedSlot));

    public QuickAccessLayout Put(QuickAccessSlot slot) =>
        this with { Slots = Slots.Where(existing => existing.Number != slot.Number).Append(slot).OrderBy(item => item.Number).ToArray() };

    public QuickAccessLayout Remove(int number) => new(Slots.Where(slot => slot.Number != number).ToArray(),
        SelectedSlot == number ? null : SelectedSlot);

    public static QuickAccessLayout FromPreviousEntries(IReadOnlyList<QuickAccessEntry> entries) =>
        new(entries.Select((entry, index) => new QuickAccessSlot(index + 1, entry)).ToArray());
}
