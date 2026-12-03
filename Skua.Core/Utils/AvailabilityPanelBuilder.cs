using Skua.Core.Models.Availability;

namespace Skua.Core.Utils;

/// <summary>
/// Turns the stored quest list and character states into the rows, summaries and agenda the Manager tab shows.
/// All the logic of the tab is here, in pure functions: time and zones are arguments, nothing is read or written.
/// </summary>
public static class AvailabilityPanelBuilder
{
    public const int AgendaDays = 7;

    /// <summary>
    /// The text shown instead of the panel when there is nothing to show.
    /// </summary>
    /// <param name="questCount">How many tracked quests the list has.</param>
    /// <param name="characterCount">How many characters have a readable state file.</param>
    /// <param name="questListPath">The path of the quest list, for the message.</param>
    /// <returns>The explanation, or an empty string when there is data to show.</returns>
    public static string EmptyMessage(int questCount, int characterCount, string questListPath)
    {
        if (questCount == 0)
            return $"The list of tracked quests is missing, empty or unreadable ({questListPath}). Start the Skua client once so it copies the default list.";
        if (characterCount == 0)
            return "No character data yet. Start Skua, log in and wait a minute: the client writes the file this tab shows.";
        return string.Empty;
    }

    /// <summary>
    /// The message about the server zone, or an empty string when the zone is known.
    /// </summary>
    public static string ZoneMessage(string zoneId, ResetClock? clock)
    {
        return clock is null ? $"The server zone '{zoneId}' is not known to this PC: return times are shown as unknown." : string.Empty;
    }

    /// <summary>
    /// "Next daily reset ... Next weekly reset ...", or an empty string when the server zone is unknown.
    /// </summary>
    public static string NextResetText(ResetClock? clock, TimeZoneInfo localZone, DateTimeOffset now)
    {
        if (clock is null)
            return string.Empty;

        string daily = AvailabilityText.Instant(clock.NextReset(ResetKind.Daily, now), clock, localZone);
        string weekly = AvailabilityText.Instant(clock.NextReset(ResetKind.Weekly, now), clock, localZone);
        return $"Next daily reset {daily}. Next weekly reset {weekly}.";
    }

    /// <summary>
    /// Reads the state of every listed character; a file that cannot be read keeps the state shown before.
    /// </summary>
    /// <param name="previous">What was shown before (may be empty).</param>
    /// <param name="listed">The characters that have a file now.</param>
    /// <param name="load">Reads one state; null for a missing or unreadable file (the store cannot tell them apart).</param>
    /// <returns>A new dictionary: loaded states, previous states for unreadable files, nothing for files that are gone.</returns>
    public static Dictionary<string, CharacterAvailabilityState> MergeStates(
        IReadOnlyDictionary<string, CharacterAvailabilityState> previous,
        IEnumerable<string> listed,
        Func<string, CharacterAvailabilityState?> load)
    {
        Dictionary<string, CharacterAvailabilityState> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (string key in listed)
        {
            CharacterAvailabilityState? state = load(key);
            if (state is not null)
                result[key] = state;
            else if (previous.TryGetValue(key, out CharacterAvailabilityState? kept))
                result[key] = kept;
        }
        return result;
    }

    /// <summary>
    /// The state of one quest for one character at one instant. The status always comes from
    /// <see cref="AvailabilityEvaluator.Evaluate"/>; a quest never read, or whose last read failed, is Unknown.
    /// </summary>
    public static AvailabilityView Evaluate(TrackedQuest quest, QuestAvailabilityState? entry, ResetClock? clock, DateTimeOffset now)
    {
        if (entry is null || !entry.EverRead)
            return new(AvailabilityStatus.Unknown, null);

        return AvailabilityEvaluator.Evaluate(quest.Kind, entry.EverRead, entry.Done, entry.LastSeenDoneUtc, entry.LockReason, clock, now);
    }

    /// <summary>
    /// Whether a snapshot read later than the last one shown may replace it (an older one must never replace a newer one).
    /// </summary>
    public static bool IsNewer(long lastAppliedSequence, long incomingSequence)
    {
        return incomingSequence > lastAppliedSequence;
    }

    /// <summary>
    /// Builds everything shown for one character.
    /// </summary>
    /// <param name="key">The state file name.</param>
    /// <param name="state">The stored state.</param>
    /// <param name="quests">The tracked quest list.</param>
    /// <param name="clock">The server clock, or null when the zone is unknown.</param>
    /// <param name="localZone">The zone of this PC.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="probe">The lookup of the client process, or null when it was not done or found nothing.</param>
    /// <param name="withAgenda">Whether to build the 7-day agenda (only the selected character needs it).</param>
    /// <param name="onlyAvailable">Whether the lists show only Available and Available (expected) quests; counts, summaries and the agenda are not affected.</param>
    public static AvailabilityCharacterData BuildCharacter(
        string key,
        CharacterAvailabilityState state,
        IReadOnlyList<TrackedQuest> quests,
        ResetClock? clock,
        TimeZoneInfo localZone,
        DateTimeOffset now,
        ProcessProbe? probe,
        bool withAgenda,
        bool onlyAvailable = false)
    {
        bool running = AvailabilityPresence.IsRunning(state, now, probe);
        bool projected = !running;

        Dictionary<int, QuestAvailabilityState> entries = new();
        foreach (QuestAvailabilityState entry in state.Quests)
            entries.TryAdd(entry.QuestId, entry);

        List<AvailabilityRowData> rows = new();
        HashSet<int> seen = new();
        foreach (TrackedQuest quest in quests)
        {
            if (!seen.Add(quest.QuestId))
                continue;

            entries.TryGetValue(quest.QuestId, out QuestAvailabilityState? entry);
            rows.Add(BuildRow(quest, entry, clock, localZone, now, projected));
        }

        List<AvailabilityGroupData> groups = BuildGroups(rows, onlyAvailable);
        string name = string.IsNullOrWhiteSpace(state.Character) ? key : state.Character;
        string note = state.FormatVersion > CharacterAvailabilityState.CurrentFormatVersion
            ? "This file was written by a newer Skua client; some data may not be shown."
            : string.Empty;

        List<AvailabilityAgendaDayData> agenda = withAgenda ? BuildAgenda(rows, clock, localZone, now) : new();
        return new AvailabilityCharacterData(
            key,
            name,
            running,
            AvailabilityPresence.Describe(state, now, running, probe),
            note,
            rows.Count(r => r.IsAvailable),
            rows.Count(r => r.Status == AvailabilityStatus.Done),
            rows.Count(r => r.Status == AvailabilityStatus.Locked),
            rows.Count(r => r.Status == AvailabilityStatus.Unknown),
            groups,
            agenda,
            string.Join("|", agenda.Select(d => d.Title + ">" + string.Join(";", d.Entries.Select(e => e.Time + "=" + e.Text)))),
            string.Join("|", groups.Select(g => g.Name + ":" + string.Join(",", g.Rows.Select(r => r.QuestId)))));
    }

    private static AvailabilityRowData BuildRow(TrackedQuest quest, QuestAvailabilityState? entry, ResetClock? clock, TimeZoneInfo localZone, DateTimeOffset now, bool projected)
    {
        AvailabilityView view = Evaluate(quest, entry, clock, now);
        bool validTime = view.AvailableAtUtc is DateTimeOffset at && at != DateTimeOffset.MaxValue && at != DateTimeOffset.MinValue;
        DateTimeOffset? availableAt = validTime ? view.AvailableAtUtc : null;

        string reason = string.Empty;
        string availableAtText = string.Empty;
        string countdown = string.Empty;
        switch (view.Status)
        {
            case AvailabilityStatus.Unknown:
                reason = entry is { LastReadFailed: true } ? "Not read yet (read failed)" : "Not read yet";
                break;
            case AvailabilityStatus.Locked:
                reason = AvailabilityText.Lock(view.LockReason);
                break;
            case AvailabilityStatus.Done:
                availableAtText = availableAt is null ? $"Returns at {AvailabilityText.UnknownTime}" : $"Returns {AvailabilityText.Instant(availableAt.Value, clock, localZone)}";
                countdown = availableAt is null ? string.Empty : AvailabilityText.Remaining(availableAt.Value - now);
                if (projected)
                    reason = "Projected from the last read";
                break;
            case AvailabilityStatus.AvailableExpected:
                availableAtText = availableAt is null ? $"Back at {AvailabilityText.UnknownTime}" : $"Back since {AvailabilityText.Instant(availableAt.Value, clock, localZone)}";
                reason = "Projected from the last read";
                break;
        }

        // A failed read keeps the last good values (the status above is from them): say so, with the time of that read.
        bool stale = entry is { LastReadFailed: true, LastCheckedUtc: not null };
        if (stale)
        {
            string readTime = AvailabilityText.ReadTime(entry!.LastCheckedUtc!.Value, clock, localZone);
            string note = entry.LastAttemptUtc > entry.LastCheckedUtc
                ? $"Stale: the last read failed, showing the read of {readTime}"
                : $"Stale: the lock check failed, showing the read of {readTime}";
            reason = reason.Length == 0 ? note : $"{reason}. {note}";
        }

        string rowName = string.IsNullOrWhiteSpace(quest.Name) ? $"Quest {quest.QuestId}" : quest.Name;
        return new AvailabilityRowData(
            quest.QuestId,
            rowName,
            CanonicalGroup(quest.Group),
            quest.Kind,
            view.Status,
            AvailabilityText.Status(view.Status),
            reason,
            availableAtText,
            countdown,
            availableAt,
            view.Status is AvailabilityStatus.Available or AvailabilityStatus.AvailableExpected,
            stale);
    }

    private static string CanonicalGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group))
            return AvailabilityGroups.Dailies;

        string trimmed = group.Trim();
        foreach (string known in AvailabilityGroups.All)
        {
            if (string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase))
                return known;
        }
        return trimmed;
    }

    private static List<AvailabilityGroupData> BuildGroups(List<AvailabilityRowData> rows, bool onlyAvailable)
    {
        List<string> order = AvailabilityGroups.All.ToList();
        order.AddRange(rows.Select(r => r.Group)
            .Where(g => !AvailabilityGroups.All.Contains(g, StringComparer.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase));

        List<AvailabilityGroupData> groups = new();
        foreach (string group in order)
        {
            List<AvailabilityRowData> inGroup = rows
                .Where(r => string.Equals(r.Group, group, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.QuestId)
                .ToList();
            string summary = inGroup.Count == 0
                ? string.Empty
                : $"{inGroup.Count(r => r.IsAvailable)} available, {inGroup.Count(r => r.Status == AvailabilityStatus.Done)} done, {inGroup.Count(r => r.Status == AvailabilityStatus.Locked)} locked, {inGroup.Count(r => r.Status == AvailabilityStatus.Unknown)} unknown";
            groups.Add(new AvailabilityGroupData(group, onlyAvailable ? inGroup.Where(r => r.IsAvailable).ToList() : inGroup, summary));
        }
        return groups;
    }

    // The next 7 days in LOCAL days, from the quests that are Done and have a usable return time.
    private static List<AvailabilityAgendaDayData> BuildAgenda(List<AvailabilityRowData> rows, ResetClock? clock, TimeZoneInfo localZone, DateTimeOffset now)
    {
        List<AvailabilityAgendaDayData> days = new();
        if (clock is null)
            return days;

        DateTimeOffset end = now.AddDays(AgendaDays);
        var returning = rows
            .Where(r => r.Status == AvailabilityStatus.Done && r.AvailableAtUtc is DateTimeOffset at && at > now && at <= end)
            .Select(r => (Row: r, At: r.AvailableAtUtc!.Value, Day: TimeZoneInfo.ConvertTime(r.AvailableAtUtc!.Value, localZone).Date))
            .ToList();

        foreach (IGrouping<DateTime, (AvailabilityRowData Row, DateTimeOffset At, DateTime Day)> day in returning.GroupBy(r => r.Day).OrderBy(g => g.Key))
        {
            List<AvailabilityAgendaEntryData> entries = day
                .GroupBy(r => r.At)
                .OrderBy(g => g.Key)
                .Select(g => new AvailabilityAgendaEntryData(
                    AvailabilityText.TimeOfDay(g.Key, clock, localZone),
                    string.Join(", ", g.Select(r => r.Row.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) + " return"))
                .ToList();
            days.Add(new AvailabilityAgendaDayData(AvailabilityText.DayTitle(day.Key), entries));
        }
        return days;
    }
}
