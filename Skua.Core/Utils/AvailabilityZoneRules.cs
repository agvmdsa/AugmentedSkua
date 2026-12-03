using Skua.Core.Models.Availability;

namespace Skua.Core.Utils;

/// <summary>
/// A server zone offered in the options list; <see cref="Id"/> is null for "Other", where the user types an id.
/// </summary>
public sealed record AvailabilityZoneChoice(string? Id, string Label);

/// <summary>
/// The result of checking a typed server zone id.
/// </summary>
/// <param name="Valid">Whether the zone may be saved.</param>
/// <param name="Id">The id to save (trimmed); empty when not valid.</param>
/// <param name="Message">Why it is not valid, or what will be used.</param>
public sealed record AvailabilityZoneCheck(bool Valid, string Id, string Message);

/// <summary>
/// Validation of the server zone option. Pure apart from the zone lookup, which can be replaced.
/// </summary>
public static class AvailabilityZoneRules
{
    public const int MaxIdLength = 100;

    public static readonly IReadOnlyList<AvailabilityZoneChoice> Choices = new AvailabilityZoneChoice[]
    {
        new("America/New_York", "US Eastern (America/New_York), the usual game server zone"),
        new("America/Chicago", "US Central (America/Chicago)"),
        new("America/Los_Angeles", "US Pacific (America/Los_Angeles)"),
        new("Etc/UTC", "UTC (Etc/UTC)"),
        new("America/Sao_Paulo", "Brazil (America/Sao_Paulo)"),
        new("Europe/London", "UK (Europe/London)"),
        new("Europe/Berlin", "Central Europe (Europe/Berlin)"),
        new("Asia/Tokyo", "Japan (Asia/Tokyo)"),
        new(null, "Other (type an id)")
    };

    /// <summary>
    /// Checks a zone id typed by the user. Nothing that is not valid may be saved.
    /// </summary>
    /// <param name="input">The text typed.</param>
    /// <param name="find">Lookup of a zone by id; null uses this PC's zones (same as <see cref="ResetClock.ResolveZone(string?)"/>).</param>
    public static AvailabilityZoneCheck Check(string? input, Func<string, TimeZoneInfo?>? find = null)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new(false, string.Empty, "Type a time zone id, for example America/New_York.");

        string id = input.Trim();
        if (id.Length > MaxIdLength)
            return new(false, string.Empty, $"A time zone id has at most {MaxIdLength} characters.");

        if (!id.All(IsAllowed) || id.Contains("..", StringComparison.Ordinal))
            return new(false, string.Empty, "A time zone id has only letters, digits, spaces and / _ - + . ( ) , characters.");

        TimeZoneInfo? zone = find is null ? ResetClock.ResolveZone(id) : ResetClock.ResolveZone(id, find);
        if (zone is null)
            return new(false, string.Empty, $"Zone '{id}' was not found on this PC. Use an IANA id (America/New_York) or a Windows id (Eastern Standard Time). Nothing was saved.");

        return new(true, id, $"Using {zone.Id}.");
    }

    private static bool IsAllowed(char c)
    {
        return char.IsAsciiLetterOrDigit(c) || c is ' ' or '/' or '_' or '-' or '+' or '.' or '(' or ')' or ',';
    }
}
