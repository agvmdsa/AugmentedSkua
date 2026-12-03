namespace Skua.Core.Models.Availability;

/// <summary>
/// Pure reset arithmetic for dailies and weeklies: no I/O, no clock of its own. The caller passes the server
/// <see cref="TimeZoneInfo"/> and every instant, so the same code runs in the client, the Manager and a test harness.
/// </summary>
public sealed class ResetClock
{
    /// <summary>
    /// The zone used until the owner changes it (hypothesis from one reading: US Eastern).
    /// </summary>
    public const string DefaultServerZoneId = "America/New_York";

    private static readonly (string Iana, string Windows)[] _knownZones =
    {
        ("America/New_York", "Eastern Standard Time"),
        ("America/Chicago", "Central Standard Time"),
        ("America/Denver", "Mountain Standard Time"),
        ("America/Los_Angeles", "Pacific Standard Time"),
        ("Etc/UTC", "UTC")
    };

    /// <summary>
    /// Creates a clock for the given server zone.
    /// </summary>
    /// <param name="serverZone">The zone the game server uses for its resets.</param>
    public ResetClock(TimeZoneInfo serverZone)
    {
        ServerZone = serverZone ?? throw new ArgumentNullException(nameof(serverZone));
    }

    /// <summary>
    /// The zone the game server uses for its resets.
    /// </summary>
    public TimeZoneInfo ServerZone { get; }

    /// <summary>
    /// Finds a zone by IANA id, then by Windows id, using the operating system.
    /// </summary>
    /// <param name="id">An IANA id (America/New_York) or a Windows id (Eastern Standard Time).</param>
    /// <returns>The zone, or <see langword="null"/> when neither form is known to this machine.</returns>
    public static TimeZoneInfo? ResolveZone(string? id)
    {
        return ResolveZone(id, TryFindSystemZone);
    }

    /// <summary>
    /// Finds a zone with a custom lookup: the id as given first, then its other form (IANA to Windows or Windows to IANA).
    /// </summary>
    /// <param name="id">An IANA id or a Windows id.</param>
    /// <param name="find">Lookup that returns <see langword="null"/> for an id it does not know.</param>
    /// <returns>The zone, or <see langword="null"/> when no form is known.</returns>
    public static TimeZoneInfo? ResolveZone(string? id, Func<string, TimeZoneInfo?> find)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        string trimmed = id.Trim();
        TimeZoneInfo? zone = find(trimmed);
        if (zone is not null)
            return zone;

        foreach (string alternate in AlternateIds(trimmed))
        {
            zone = find(alternate);
            if (zone is not null)
                return zone;
        }
        return null;
    }

    /// <summary>
    /// The first reset strictly after <paramref name="after"/>.
    /// </summary>
    /// <param name="kind">Daily (next 00:00 server time) or Weekly (next Friday 00:00 server time).</param>
    /// <param name="after">The instant to start from; a reset exactly at this instant does not count.</param>
    /// <returns>The reset as a UTC instant. <see cref="DateTimeOffset.MaxValue"/> is a sentinel for "no usable time" when <paramref name="after"/> is at the edge of the date range: callers must not do arithmetic on it and should display "unknown".</returns>
    public DateTimeOffset NextReset(ResetKind kind, DateTimeOffset after)
    {
        try
        {
            return FindNextReset(kind, after);
        }
        catch (ArgumentOutOfRangeException)
        {
            // An instant at the very edge of the supported range has no next reset that can be represented.
            return DateTimeOffset.MaxValue;
        }
    }

    private DateTimeOffset FindNextReset(ResetKind kind, DateTimeOffset after)
    {
        DateTime day = TimeZoneInfo.ConvertTime(after, ServerZone).Date;
        int step = 1;
        if (kind == ResetKind.Weekly)
        {
            int daysToFriday = ((int)DayOfWeek.Friday - (int)day.DayOfWeek + 7) % 7;
            day = day.AddDays(daysToFriday);
            step = 7;
        }

        DateTimeOffset candidate = ToUtcInstant(day);
        while (candidate <= after)
        {
            day = day.AddDays(step);
            candidate = ToUtcInstant(day);
        }
        return candidate;
    }

    /// <summary>
    /// Whether at least one reset happened after <paramref name="since"/> and not after <paramref name="now"/>.
    /// </summary>
    /// <param name="kind">Daily or Weekly.</param>
    /// <param name="since">The earlier instant (for example when a quest was last seen done).</param>
    /// <param name="now">The later instant.</param>
    /// <returns><see langword="true"/> when the quest has come back in between.</returns>
    public bool HasResetBetween(ResetKind kind, DateTimeOffset since, DateTimeOffset now)
    {
        return NextReset(kind, since) <= now;
    }

    /// <summary>
    /// Converts an instant to the server wall clock.
    /// </summary>
    /// <param name="instant">Any instant.</param>
    /// <returns>The same instant with the server offset.</returns>
    public DateTimeOffset ToServerTime(DateTimeOffset instant)
    {
        return TimeZoneInfo.ConvertTime(instant, ServerZone);
    }

    // The instant at which the server wall clock first reads the given midnight. A midnight that does not exist
    // (clock jumps over it) moves to the first valid time after it; one that happens twice uses its first pass.
    private DateTimeOffset ToUtcInstant(DateTime serverWallClock)
    {
        DateTime unspecified = DateTime.SpecifyKind(serverWallClock, DateTimeKind.Unspecified);
        while (ServerZone.IsInvalidTime(unspecified))
            unspecified = unspecified.AddMinutes(30);

        TimeSpan offset = ServerZone.IsAmbiguousTime(unspecified)
            ? ServerZone.GetAmbiguousTimeOffsets(unspecified).Max()
            : ServerZone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static TimeZoneInfo? TryFindSystemZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }

    private static IEnumerable<string> AlternateIds(string id)
    {
        foreach ((string iana, string windows) in _knownZones)
        {
            if (string.Equals(id, iana, StringComparison.OrdinalIgnoreCase))
                yield return windows;
            else if (string.Equals(id, windows, StringComparison.OrdinalIgnoreCase))
                yield return iana;
        }

        string? converted = ConvertWithSystem(id);
        if (converted is not null)
            yield return converted;
    }

    private static string? ConvertWithSystem(string id)
    {
        try
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out string? windowsId))
                return windowsId;
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out string? ianaId))
                return ianaId;
        }
        catch (Exception)
        {
            // The conversion needs ICU; without it the table above is the only fallback.
        }
        return null;
    }
}
