using Newtonsoft.Json;

namespace Skua.Core.Models.Availability;

/// <summary>
/// Notification choices of one group.
/// </summary>
public class AvailabilityGroupOptions
{
    /// <summary>
    /// Whether the Manager highlights (and, with <see cref="Beep"/>, beeps for) quests of this group that come back.
    /// </summary>
    [JsonProperty("Notify")]
    public bool Notify { get; set; } = true;

    /// <summary>
    /// Whether the Manager also plays a beep.
    /// </summary>
    [JsonProperty("Beep")]
    public bool Beep { get; set; }
}

/// <summary>
/// The options of the availability tracker. They live in their own file (not in Skua.settings.json): that file is
/// rewritten whole by every running Skua process from its own copy, so an option set in the Manager could be lost.
/// </summary>
public class AvailabilityOptions
{
    /// <summary>
    /// IANA or Windows id of the zone the game server resets in.
    /// </summary>
    [JsonProperty("ServerZoneId")]
    public string ServerZoneId { get; set; } = ResetClock.DefaultServerZoneId;

    /// <summary>
    /// Whether the Manager list shows only available quests.
    /// </summary>
    [JsonProperty("ShowOnlyAvailable")]
    public bool ShowOnlyAvailable { get; set; }

    [JsonProperty("Groups")]
    public Dictionary<string, AvailabilityGroupOptions> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [AvailabilityGroups.Dailies] = new(),
        [AvailabilityGroups.Weeklies] = new(),
        [AvailabilityGroups.Ultras] = new()
    };

    /// <summary>
    /// The options of one group (defaults when the group has none).
    /// </summary>
    /// <param name="group">One of <see cref="AvailabilityGroups"/>.</param>
    /// <returns>The group options.</returns>
    public AvailabilityGroupOptions ForGroup(string group)
    {
        return Groups.TryGetValue(group, out AvailabilityGroupOptions? options) && options is not null ? options : new();
    }
}
