using Skua.Core.Models.Availability;

namespace Skua.Core.Utils;

/// <summary>
/// One quest of one character as the Manager sees it now (taken from the rows <see cref="AvailabilityPanelBuilder"/> builds,
/// so the status rules exist only once).
/// </summary>
/// <param name="QuestId">The quest ID.</param>
/// <param name="Name">The quest name.</param>
/// <param name="Group">The canonical group.</param>
/// <param name="Status">The evaluated status.</param>
/// <param name="AvailableAtUtc">The return instant when Done (or the instant it came back when Available (expected)), or null.</param>
/// <param name="IsStale">Whether the last read of this quest failed (the status comes from an older read).</param>
public sealed record AvailabilityQuestObservation(int QuestId, string Name, string Group, AvailabilityStatus Status, DateTimeOffset? AvailableAtUtc, bool IsStale);

/// <summary>
/// One character in one pass.
/// </summary>
/// <param name="Key">The state file name.</param>
/// <param name="Name">The character name written in the file.</param>
/// <param name="Quests">The quests of the character.</param>
public sealed record AvailabilityCharacterObservation(string Key, string Name, IReadOnlyList<AvailabilityQuestObservation> Quests);

/// <summary>
/// Decides which quests "came back". Pure: no clock, no files, no timers; the time and the options are arguments.
/// A quest notifies only when it was seen Done and is now Available or Available (expected) in a later pass, once per return.
/// The first sight of a character, of a quest, a changed character name, a changed server zone, a stale row and an
/// Unknown to Available change never notify. A burst is one <see cref="AvailabilityReturnNotice"/> per character.
/// </summary>
public sealed class AvailabilityTransitionDetector
{
    // A notified return is remembered this long (a return instant older than that can no longer repeat).
    private static readonly TimeSpan RememberFor = TimeSpan.FromDays(14);

    private readonly Dictionary<string, CharacterMemory> _characters = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Key, int QuestId, long ReturnTicks)> _notified = new();
    private string? _zoneKey;

    /// <summary>
    /// Looks at one pass of every character.
    /// </summary>
    /// <param name="characters">What the files say now.</param>
    /// <param name="zoneKey">Identifies the server zone in use ("(unknown)" while it cannot be resolved); a change records a new baseline, because moved reset times are not quests coming back.</param>
    /// <param name="options">The notification choices per group.</param>
    /// <param name="now">The current instant.</param>
    /// <returns>One notice per character that has quests that came back and are wanted by the options; empty on a baseline.</returns>
    public IReadOnlyList<AvailabilityReturnNotice> Observe(IReadOnlyList<AvailabilityCharacterObservation> characters, string zoneKey, AvailabilityOptions options, DateTimeOffset now)
    {
        bool zoneChanged = !string.Equals(_zoneKey, zoneKey, StringComparison.Ordinal);
        if (zoneChanged)
        {
            _characters.Clear();
            _zoneKey = zoneKey;
        }
        Prune(now);

        List<AvailabilityReturnNotice> notices = new();
        foreach (AvailabilityCharacterObservation character in characters)
        {
            if (!_characters.TryGetValue(character.Key, out CharacterMemory? memory) || !string.Equals(memory.Name, character.Name, StringComparison.OrdinalIgnoreCase))
            {
                // First sight of this file (or another character in it): remember, announce nothing.
                memory = new CharacterMemory(character.Name);
                _characters[character.Key] = memory;
                foreach (AvailabilityQuestObservation quest in character.Quests)
                    memory.Quests.TryAdd(quest.QuestId, new QuestMemory(quest.Status, quest.AvailableAtUtc));
                continue;
            }

            List<AvailabilityReturnedQuest> returned = new();
            bool beep = false;
            foreach (AvailabilityQuestObservation quest in character.Quests)
            {
                // A stale row shows an older read: it is neither a reason to notify nor a new fact to remember.
                if (quest.IsStale)
                    continue;

                if (!memory.Quests.TryGetValue(quest.QuestId, out QuestMemory? before))
                {
                    memory.Quests[quest.QuestId] = new QuestMemory(quest.Status, quest.AvailableAtUtc);
                    continue;
                }

                AvailabilityStatus previous = before.Status;
                if (quest.Status == previous)
                {
                    if (quest.Status == AvailabilityStatus.Done && quest.AvailableAtUtc is not null)
                        before.ReturnAtUtc = quest.AvailableAtUtc;
                    continue;
                }

                bool back = (quest.Status is AvailabilityStatus.Available or AvailabilityStatus.AvailableExpected)
                    && before.DoneSeen
                    && (previous is AvailabilityStatus.Done or AvailabilityStatus.Locked);
                DateTimeOffset? returnAt = before.ReturnAtUtc;

                before.Status = quest.Status;
                before.DoneSeen = quest.Status == AvailabilityStatus.Done || (before.DoneSeen && quest.Status == AvailabilityStatus.Locked);
                before.ReturnAtUtc = quest.Status == AvailabilityStatus.Done ? quest.AvailableAtUtc : returnAt;

                if (!back)
                    continue;

                // The same return (same quest, same reset instant) is announced once.
                if (returnAt is DateTimeOffset at && !_notified.Add((character.Key.ToLowerInvariant(), quest.QuestId, at.UtcTicks)))
                    continue;

                AvailabilityGroupOptions group = options.ForGroup(quest.Group);
                if (!group.Notify && !group.Beep)
                    continue;

                returned.Add(new AvailabilityReturnedQuest(quest.QuestId, quest.Name, quest.Group, previous, quest.Status, returnAt, group.Notify));
                beep |= group.Beep;
            }

            if (returned.Count > 0)
                notices.Add(new AvailabilityReturnNotice(character.Key, character.Name, returned, beep));
        }

        return notices;
    }

    private void Prune(DateTimeOffset now)
    {
        _notified.RemoveWhere(n => now.UtcTicks - n.ReturnTicks > RememberFor.Ticks);
    }

    private sealed class CharacterMemory
    {
        public CharacterMemory(string name)
        {
            Name = name;
        }

        public string Name { get; }
        public Dictionary<int, QuestMemory> Quests { get; } = new();
    }

    private sealed class QuestMemory
    {
        public QuestMemory(AvailabilityStatus status, DateTimeOffset? returnAtUtc)
        {
            Status = status;
            DoneSeen = status == AvailabilityStatus.Done;
            ReturnAtUtc = status == AvailabilityStatus.Done ? returnAtUtc : null;
        }

        public AvailabilityStatus Status { get; set; }

        // True from the moment the quest was seen Done until it is announced or leaves Done for something other than Locked.
        public bool DoneSeen { get; set; }
        public DateTimeOffset? ReturnAtUtc { get; set; }
    }
}
