using Skua.Core.Models.Availability;

namespace Skua.Core.Interfaces.Services;

/// <summary>
/// Reads and writes the availability files under the Skua folder: the quest list, the options and one state file per character.
/// </summary>
public interface IAvailabilityStore
{
    /// <summary>
    /// The last problem a read or write found (an unreadable or unwritable file), or null.
    /// Best effort: it is the message of whichever call failed last (any thread) and is never cleared, so it is not a status signal.
    /// </summary>
    string? LastError { get; }

    /// <summary>
    /// Reads the tracked quest list.
    /// </summary>
    /// <returns>The list; empty when the file is missing or unreadable (see <see cref="LastError"/>).</returns>
    List<TrackedQuest> LoadQuestList();

    /// <summary>
    /// Reads the options.
    /// </summary>
    /// <returns>The options; defaults when the file is missing or unreadable.</returns>
    AvailabilityOptions LoadOptions();

    /// <summary>
    /// Writes the options atomically.
    /// </summary>
    /// <param name="options">The options to keep.</param>
    void SaveOptions(AvailabilityOptions options);

    /// <summary>
    /// Lists the characters that have a state file.
    /// </summary>
    /// <returns>The file names without extension, sorted.</returns>
    IReadOnlyList<string> ListCharacters();

    /// <summary>
    /// Reads the state file of one character.
    /// </summary>
    /// <param name="character">The character name (or the file name returned by <see cref="ListCharacters"/>).</param>
    /// <returns>
    /// The state, or null. Null means BOTH "there is no file" and "the file is unreadable" (busy, corrupt, larger than 5 MB).
    /// A writer must therefore keep the state it loaded in memory, create a new state only when the file is genuinely absent
    /// (or after a successful read), and never overwrite the file after a failed read.
    /// <see cref="CharacterAvailabilityState.FormatVersion"/> is written but not checked here: readers decide what to do with a version they do not know.
    /// </returns>
    CharacterAvailabilityState? LoadState(string character);

    /// <summary>
    /// Writes the state file of one character atomically (temporary file, then move).
    /// </summary>
    /// <param name="state">The state to keep.</param>
    /// <returns>Whether the file was written. False too when the file name (sanitised from the character name) already belongs to another character.</returns>
    bool SaveState(CharacterAvailabilityState state);
}
