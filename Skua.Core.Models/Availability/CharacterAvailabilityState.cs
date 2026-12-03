using Newtonsoft.Json;

namespace Skua.Core.Models.Availability;

/// <summary>
/// The file the client writes for one character and the Manager reads.
/// </summary>
public class CharacterAvailabilityState
{
    /// <summary>
    /// The version of this file format.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    [JsonProperty("FormatVersion")]
    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>
    /// The character (login) name.
    /// </summary>
    [JsonProperty("Character")]
    public string Character { get; set; } = string.Empty;

    /// <summary>
    /// When the client last wrote this file.
    /// </summary>
    [JsonProperty("UpdatedUtc")]
    public DateTimeOffset UpdatedUtc { get; set; }

    /// <summary>
    /// Whether a client was logged in with this character when the file was written.
    /// </summary>
    [JsonProperty("Online")]
    public bool Online { get; set; }

    /// <summary>
    /// The process id of the client that wrote the file (0 when unknown).
    /// </summary>
    [JsonProperty("ClientProcessId")]
    public int ClientProcessId { get; set; }

    /// <summary>
    /// The start time of that process, to tell it from a later process that reused the id.
    /// </summary>
    [JsonProperty("ClientStartedUtc")]
    public DateTimeOffset? ClientStartedUtc { get; set; }

    /// <summary>
    /// The last error the client reported while reading, or null.
    /// </summary>
    [JsonProperty("LastError")]
    public string? LastError { get; set; }

    [JsonProperty("Quests")]
    public List<QuestAvailabilityState> Quests { get; set; } = new();

    /// <summary>
    /// Finds the state of one quest.
    /// </summary>
    /// <param name="questId">The quest ID.</param>
    /// <returns>The state, or null when the quest has no entry.</returns>
    public QuestAvailabilityState? Find(int questId)
    {
        return Quests.Find(q => q.QuestId == questId);
    }
}
