using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Skua.Core.Models.Availability;

/// <summary>
/// What the client last read for one tracked quest of one character.
/// A failed or unreliable read never changes <see cref="Done"/>, <see cref="LastSeenDoneUtc"/>, <see cref="LastCheckedUtc"/>
/// or <see cref="LockReason"/>: it only sets <see cref="LastReadFailed"/> and <see cref="LastAttemptUtc"/>.
/// </summary>
public class QuestAvailabilityState
{
    /// <summary>
    /// The quest ID this state belongs to.
    /// </summary>
    [JsonProperty("QuestId")]
    public int QuestId { get; set; }

    /// <summary>
    /// The flag at the last successful read. Meaningless while <see cref="EverRead"/> is false (it is false then,
    /// but that does not mean "not done").
    /// </summary>
    [JsonProperty("Done")]
    public bool Done { get; set; }

    /// <summary>
    /// When the flag was first seen set in its current period.
    /// </summary>
    [JsonProperty("LastSeenDoneUtc")]
    public DateTimeOffset? LastSeenDoneUtc { get; set; }

    /// <summary>
    /// When the flag was last read successfully (null: never read).
    /// </summary>
    [JsonProperty("LastCheckedUtc")]
    public DateTimeOffset? LastCheckedUtc { get; set; }

    /// <summary>
    /// Why the last successful read found the quest locked for this character (<see cref="Availability.LockReason.None"/> when it is not).
    /// </summary>
    [JsonProperty("LockReason")]
    [JsonConverter(typeof(StringEnumConverter))]
    public LockReason LockReason { get; set; }

    /// <summary>
    /// Whether the most recent attempt to read the flag failed (not logged in, game function error, quest data not loaded).
    /// The values above are then from an earlier successful read, or from none.
    /// </summary>
    [JsonProperty("LastReadFailed")]
    public bool LastReadFailed { get; set; }

    /// <summary>
    /// When the flag was last attempted, successful or not (null: never attempted).
    /// </summary>
    [JsonProperty("LastAttemptUtc")]
    public DateTimeOffset? LastAttemptUtc { get; set; }

    /// <summary>
    /// Whether a read ever succeeded for this quest and character. Pass it as <c>everRead</c> to
    /// <see cref="AvailabilityEvaluator.Evaluate"/>. Derived from <see cref="LastCheckedUtc"/>, so it cannot disagree with it.
    /// </summary>
    [JsonIgnore]
    public bool EverRead => LastCheckedUtc is not null;
}
