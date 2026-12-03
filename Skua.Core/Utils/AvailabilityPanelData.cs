using Skua.Core.Models.Availability;

namespace Skua.Core.Utils;

/// <summary>
/// What the Manager could find out about the process that wrote a state file.
/// </summary>
/// <param name="Exists">Whether a process with that id is running.</param>
/// <param name="StartedUtc">When it started, or null when that could not be read.</param>
public readonly record struct ProcessProbe(bool Exists, DateTimeOffset? StartedUtc);

/// <summary>
/// One quest row, already turned into the text the tab shows.
/// </summary>
public sealed record AvailabilityRowData(
    int QuestId,
    string Name,
    string Group,
    ResetKind Kind,
    AvailabilityStatus Status,
    string StatusText,
    string ReasonText,
    string AvailableAtText,
    string CountdownText,
    DateTimeOffset? AvailableAtUtc,
    bool IsAvailable,
    bool IsStale);

/// <summary>
/// The rows of one group with its summary line.
/// </summary>
public sealed record AvailabilityGroupData(string Name, IReadOnlyList<AvailabilityRowData> Rows, string Summary);

/// <summary>
/// One line of the agenda: a time (local, with the server time) and the quests that come back then.
/// </summary>
public sealed record AvailabilityAgendaEntryData(string Time, string Text);

/// <summary>
/// One local day of the agenda.
/// </summary>
public sealed record AvailabilityAgendaDayData(string Title, IReadOnlyList<AvailabilityAgendaEntryData> Entries);

/// <summary>
/// Everything the tab shows for one character at one instant.
/// </summary>
public sealed record AvailabilityCharacterData(
    string Key,
    string Name,
    bool ClientRunning,
    string ConnectionText,
    string Note,
    int AvailableCount,
    int DoneCount,
    int LockedCount,
    int UnknownCount,
    IReadOnlyList<AvailabilityGroupData> Groups,
    IReadOnlyList<AvailabilityAgendaDayData> Agenda,
    string AgendaKey,
    string StructureKey);
