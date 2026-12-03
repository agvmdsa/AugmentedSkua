using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Skua.Core.Models.Availability;

/// <summary>
/// One quest whose daily or weekly flag is tracked. The list is a JSON file the owner can edit.
/// </summary>
public class TrackedQuest
{
    /// <summary>
    /// The quest ID in the game.
    /// </summary>
    [JsonProperty("QuestId")]
    public int QuestId { get; set; }

    /// <summary>
    /// The name shown in the list.
    /// </summary>
    [JsonProperty("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Daily or Weekly.
    /// </summary>
    [JsonProperty("Kind")]
    [JsonConverter(typeof(StringEnumConverter))]
    public ResetKind Kind { get; set; }

    /// <summary>
    /// One of <see cref="AvailabilityGroups"/>.
    /// </summary>
    [JsonProperty("Group")]
    public string Group { get; set; } = AvailabilityGroups.Dailies;

    /// <summary>
    /// The script that does this quest, when known (not used in v1).
    /// </summary>
    [JsonProperty("Script")]
    public string? Script { get; set; }

    /// <summary>
    /// The achievement field of the quest (sField), for example id2 or iw0. Only a fallback: the shipped quest data
    /// is stale for some quests, so the reader takes the field of the quest object loaded by the game when it has one.
    /// </summary>
    [JsonProperty("Field")]
    public string Field { get; set; } = string.Empty;

    /// <summary>
    /// The achievement index of the quest (iIndex). Only a fallback, like <see cref="Field"/>.
    /// </summary>
    [JsonProperty("Index")]
    public int Index { get; set; }

    /// <summary>
    /// The quest slot (iSlot); negative when the quest has no progress requirement.
    /// </summary>
    [JsonProperty("Slot")]
    public int Slot { get; set; } = -1;

    /// <summary>
    /// The quest value (iValue) the slot must reach.
    /// </summary>
    [JsonProperty("Value")]
    public int Value { get; set; }

    /// <summary>
    /// The level needed to take the quest.
    /// </summary>
    [JsonProperty("Level")]
    public int Level { get; set; }

    /// <summary>
    /// Whether the quest needs membership.
    /// </summary>
    [JsonProperty("Upgrade")]
    public bool Upgrade { get; set; }
}
