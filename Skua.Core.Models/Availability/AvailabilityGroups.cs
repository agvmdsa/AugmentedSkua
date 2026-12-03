namespace Skua.Core.Models.Availability;

/// <summary>
/// The names of the groups a tracked quest can be shown under.
/// </summary>
public static class AvailabilityGroups
{
    public const string Dailies = "Dailies";
    public const string Weeklies = "Weeklies";
    public const string Ultras = "Ultras";

    /// <summary>
    /// Every group, in display order.
    /// </summary>
    public static readonly string[] All = { Dailies, Weeklies, Ultras };
}
