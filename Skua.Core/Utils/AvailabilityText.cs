using Skua.Core.Models.Availability;
using System.Globalization;

namespace Skua.Core.Utils;

/// <summary>
/// The wording and time formats of the availability tab. Pure: no clock of its own, no I/O.
/// </summary>
public static class AvailabilityText
{
    public const string UnknownTime = "unknown time";

    private static readonly CultureInfo _culture = CultureInfo.InvariantCulture;

    /// <summary>
    /// A return time in local time with the server time, for example "Fri 04 Dec 02:00 (server Fri 00:00)".
    /// </summary>
    /// <param name="utc">The instant. <see cref="DateTimeOffset.MaxValue"/> (the "no usable time" sentinel) gives "unknown time".</param>
    /// <param name="clock">The server clock, or null when the server zone is unknown (then "unknown time").</param>
    /// <param name="localZone">The zone of this PC.</param>
    public static string Instant(DateTimeOffset utc, ResetClock? clock, TimeZoneInfo localZone)
    {
        if (!TryConvert(utc, clock, localZone, out DateTimeOffset local, out DateTimeOffset server))
            return UnknownTime;
        return $"{local.ToString("ddd dd MMM HH:mm", _culture)} (server {server.ToString("ddd HH:mm", _culture)})";
    }

    /// <summary>
    /// The instant of a stored read: local time with the server time, or the local time alone when the server zone is unknown.
    /// </summary>
    public static string ReadTime(DateTimeOffset utc, ResetClock? clock, TimeZoneInfo localZone)
    {
        if (clock is not null)
            return Instant(utc, clock, localZone);

        try
        {
            return TimeZoneInfo.ConvertTime(utc, localZone).ToString("ddd dd MMM HH:mm", _culture);
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or InvalidTimeZoneException)
        {
            return UnknownTime;
        }
    }

    /// <summary>
    /// A time of day for the agenda, for example "02:00 (server Fri 00:00)".
    /// </summary>
    public static string TimeOfDay(DateTimeOffset utc, ResetClock? clock, TimeZoneInfo localZone)
    {
        if (!TryConvert(utc, clock, localZone, out DateTimeOffset local, out DateTimeOffset server))
            return UnknownTime;
        return $"{local.ToString("HH:mm", _culture)} (server {server.ToString("ddd HH:mm", _culture)})";
    }

    /// <summary>
    /// The title of an agenda day, for example "Fri 04 Dec".
    /// </summary>
    public static string DayTitle(DateTime localDay)
    {
        return localDay.ToString("ddd dd MMM", _culture);
    }

    /// <summary>
    /// A countdown such as "3h 05m 09s", "1d 2h 05m" or "now".
    /// </summary>
    public static string Remaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return "now";
        if (remaining.TotalDays >= 1)
            return $"{(int)remaining.TotalDays}d {remaining.Hours}h {remaining.Minutes:D2}m";
        return $"{remaining.Hours}h {remaining.Minutes:D2}m {remaining.Seconds:D2}s";
    }

    /// <summary>
    /// An age such as "under a minute", "5m", "2h 03m" or "1d 4h".
    /// </summary>
    public static string Age(TimeSpan age)
    {
        if (age < TimeSpan.FromMinutes(1))
            return "under a minute";
        if (age.TotalDays >= 1)
            return $"{(int)age.TotalDays}d {age.Hours}h";
        if (age.TotalHours >= 1)
            return $"{(int)age.TotalHours}h {age.Minutes:D2}m";
        return $"{(int)age.TotalMinutes}m";
    }

    /// <summary>
    /// Plain English reason a quest cannot be taken.
    /// </summary>
    public static string Lock(LockReason reason)
    {
        return reason switch
        {
            LockReason.QuestChain => "Quest chain not reached",
            LockReason.Membership => "Membership needed",
            LockReason.Level => "Level too low",
            _ => "Locked"
        };
    }

    public static string Status(AvailabilityStatus status)
    {
        return status switch
        {
            AvailabilityStatus.Done => "Done",
            AvailabilityStatus.Available => "Available",
            AvailabilityStatus.Locked => "Locked",
            AvailabilityStatus.AvailableExpected => "Available (expected)",
            _ => "Unknown"
        };
    }

    // Never does arithmetic on the sentinel and never throws: a time that cannot be shown is "unknown time".
    private static bool TryConvert(DateTimeOffset utc, ResetClock? clock, TimeZoneInfo localZone, out DateTimeOffset local, out DateTimeOffset server)
    {
        local = default;
        server = default;
        if (clock is null || utc == DateTimeOffset.MaxValue || utc == DateTimeOffset.MinValue)
            return false;

        try
        {
            local = TimeZoneInfo.ConvertTime(utc, localZone);
            server = clock.ToServerTime(utc);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or InvalidTimeZoneException)
        {
            return false;
        }
    }
}
