namespace Skua.Core.Models.Availability;

/// <summary>
/// One quest that came back (it was Done and is now Available or Available (expected)).
/// </summary>
/// <param name="QuestId">The quest ID.</param>
/// <param name="Name">The quest name.</param>
/// <param name="Group">One of <see cref="AvailabilityGroups"/>.</param>
/// <param name="Previous">The status before (Done, or Locked after a Done).</param>
/// <param name="Current">The status now (Available or AvailableExpected).</param>
/// <param name="AvailableAtUtc">The return instant of the Done period that ended, or null when it was not known.</param>
/// <param name="Highlight">Whether the options of its group ask for a highlight.</param>
public sealed record AvailabilityReturnedQuest(
    int QuestId,
    string Name,
    string Group,
    AvailabilityStatus Previous,
    AvailabilityStatus Current,
    DateTimeOffset? AvailableAtUtc,
    bool Highlight);

/// <summary>
/// Everything that came back for one character in one pass: one notice per character, however many quests returned at once.
/// </summary>
/// <param name="CharacterKey">The state file name, which identifies the character in the Manager.</param>
/// <param name="CharacterName">The character name.</param>
/// <param name="Quests">The quests that came back (at least one).</param>
/// <param name="Beep">Whether a group of these quests asks for a beep.</param>
public sealed record AvailabilityReturnNotice(string CharacterKey, string CharacterName, IReadOnlyList<AvailabilityReturnedQuest> Quests, bool Beep)
{
    /// <summary>
    /// "3 quests are available again for Name: A, B and 1 more (Dailies 2, Weeklies 1)".
    /// </summary>
    public string Summary
    {
        get
        {
            const int shown = 3;
            int count = Quests.Count;
            List<string> names = Quests.Take(shown).Select(q => q.Name).ToList();
            string list = count > shown ? string.Join(", ", names) + $" and {count - shown} more" : names.Count > 1 ? string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] : string.Join(", ", names);
            string groups = string.Join(", ", Quests.GroupBy(q => q.Group, StringComparer.OrdinalIgnoreCase).Select(g => $"{g.Key} {g.Count()}"));
            return $"{count} {(count == 1 ? "quest is" : "quests are")} available again for {CharacterName}: {list} ({groups})";
        }
    }
}
