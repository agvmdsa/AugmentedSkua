using Skua.Core.Interfaces.Services;
using Skua.Core.Models.Availability;
using System.Globalization;

namespace Skua.Core.Services;

/// <summary>
/// The logged-in character as the game reports it. Null from <see cref="IAvailabilityGame.GetPlayer"/> means "not ready to read".
/// </summary>
/// <param name="Character">The character name (the login name).</param>
/// <param name="Level">The character level.</param>
/// <param name="IsMember">Whether the account is a member (upgraded).</param>
public sealed record AvailabilityPlayer(string Character, int Level, bool IsMember);

/// <summary>
/// The fields of a quest that the game has loaded (never the stale shipped quest data).
/// </summary>
/// <param name="Field">The achievement field, empty when the live quest has none.</param>
/// <param name="Index">The achievement index.</param>
/// <param name="Slot">The quest value slot, negative when none.</param>
/// <param name="Value">The quest value needed.</param>
/// <param name="Level">The level needed.</param>
/// <param name="Upgrade">Whether the quest is members only.</param>
public sealed record AvailabilityLiveQuest(string Field, int Index, int Slot, int Value, int Level, bool Upgrade);

/// <summary>
/// The small part of the game the tracker needs. Implemented over Flash in <see cref="AvailabilityService"/> and by fakes in the harness.
/// </summary>
public interface IAvailabilityGame
{
    /// <summary>
    /// The character, or null when not logged in, the world is not loaded or the character is not playing yet.
    /// </summary>
    AvailabilityPlayer? GetPlayer();

    /// <summary>
    /// Asks the game to load quests (at most <see cref="AvailabilityTracker.MaxBatchSize"/> ids).
    /// </summary>
    void LoadQuests(int[] ids);

    /// <summary>
    /// Waits, bounded by the timeout, until every quest is loaded.
    /// </summary>
    /// <returns>True when all of them are loaded.</returns>
    bool WaitForQuests(int[] ids, TimeSpan timeout);

    /// <summary>
    /// Gets a loaded quest.
    /// </summary>
    bool TryGetQuest(int id, out AvailabilityLiveQuest? quest);

    /// <summary>
    /// Calls a game function and returns the raw answer. Returns null or throws when the call failed; never a made-up value.
    /// </summary>
    string? ReadString(string path, params object[] args);
}

/// <summary>
/// What the tracker needs from the client besides the game: whether a Skua script runs and a bounded pause for pacing.
/// </summary>
public interface IAvailabilityEnvironment
{
    /// <summary>
    /// Whether a Skua script is running (the periodic reads are paused then so they never compete with the script).
    /// </summary>
    bool ScriptRunning { get; }

    /// <summary>
    /// Pauses the calling pool thread for a short time.
    /// </summary>
    void Sleep(int milliseconds);
}

/// <summary>
/// The decision logic of the availability writer: when to read, what a failed read keeps, what is written. It only depends on
/// <see cref="IAvailabilityGame"/> and <see cref="IAvailabilityStore"/>, so it runs against fakes. It never throws.
/// </summary>
public sealed class AvailabilityTracker
{
    /// <summary>
    /// The game loads at most this many quests per request.
    /// </summary>
    public const int MaxBatchSize = 29;

    private const int RefreshMinutes = 5;
    private const int SettleSeconds = 10;
    private const int AfterTurnInDelaySeconds = 3;
    private const int ConfirmRetrySeconds = 30;
    private const int MaxTurnInConfirmations = 3;
    private const int UntrackedRetryMinutes = 30;
    // A pass makes about 190 game calls: a short pause after every few of them keeps it from being a burst (about 1.5 s extra).
    internal const int PacingEveryCalls = 2;
    internal const int PacingMilliseconds = 15;
    private const int AllFailedRetrySeconds = 60;
    private static readonly TimeSpan _loadTimeout = TimeSpan.FromSeconds(20);

    private readonly IAvailabilityGame _game;
    private readonly IAvailabilityEnvironment _environment;
    private readonly IAvailabilityStore _store;
    private readonly Func<string, bool> _stateFileExists;
    private readonly Action<string> _log;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly int _processId;
    private readonly DateTimeOffset? _processStartedUtc;

    // _gate guards the in-memory state only (no Flash, no store, no log sink under it). _writeLock serialises the file writes.
    private readonly object _gate = new();
    private readonly object _writeLock = new();
    private readonly SemaphoreSlim _pass = new(1, 1);
    private readonly HashSet<string> _reported = new();
    private readonly Dictionary<int, DateTimeOffset> _untrackedUntil = new();
    private readonly Dictionary<int, int> _pendingTurnIns = new();
    private List<TrackedQuest> _quests = new();
    private CharacterAvailabilityState? _state;
    private ResetClock? _clock;
    private string _clockZoneId = string.Empty;
    private bool _onlineWritten;
    private bool _baselineDone;
    private DateTimeOffset _loginSeenUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _notBeforeUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextReadUtc = DateTimeOffset.MinValue;
    private volatile bool _loggedInSeen;
    private volatile bool _refreshRequested;
    private volatile bool _stopped;
    private int _session;
    private long _snapshotSequence;
    private long _writtenSequence;
    private bool _nextReadIsPeriodic = true;
    private int _callsSincePause;

    public AvailabilityTracker(IAvailabilityGame game, IAvailabilityEnvironment environment, IAvailabilityStore store, Func<string, bool> stateFileExists, Action<string> log, Func<DateTimeOffset> utcNow, int processId, DateTimeOffset? processStartedUtc)
    {
        _game = game;
        _environment = environment;
        _store = store;
        _stateFileExists = stateFileExists;
        _log = log;
        _utcNow = utcNow;
        _processId = processId;
        _processStartedUtc = processStartedUtc;
    }

    /// <summary>
    /// The last problem found, or null.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Whether the game said a character logged in (and it did not log out since).
    /// </summary>
    public bool LoggedInSeen => _loggedInSeen && !_stopped;

    /// <summary>
    /// The game announced a login: the next read waits for the character data and is a silent baseline.
    /// </summary>
    public void NoteLogin()
    {
        Interlocked.Increment(ref _session);
        lock (_gate)
        {
            _loginSeenUtc = _utcNow();
            _baselineDone = false;
            _untrackedUntil.Clear();
            _pendingTurnIns.Clear();
            _reported.Clear();
        }
        _loggedInSeen = true;
        _refreshRequested = true;
    }

    /// <summary>
    /// The game announced a logout: running reads are dropped at once (synchronous and cheap, so a quick re-login is never cancelled by it).
    /// The file write is <see cref="MarkOfflineIfStill"/>.
    /// </summary>
    /// <returns>The session that ended; pass it to <see cref="MarkOfflineIfStill"/>.</returns>
    public int NoteLogoutNow()
    {
        _loggedInSeen = false;
        return Interlocked.Increment(ref _session);
    }

    /// <summary>
    /// Logout with the offline write in the same call.
    /// </summary>
    public void NoteLogout()
    {
        MarkOfflineIfStill(NoteLogoutNow());
    }

    /// <summary>
    /// Writes the offline state unless a newer login or logout happened since the given session ended.
    /// </summary>
    public void MarkOfflineIfStill(int endedSession)
    {
        if (Volatile.Read(ref _session) == endedSession)
            MarkOffline();
    }

    /// <summary>
    /// Stops for good (the client is closing) and writes the offline state.
    /// </summary>
    public void Stop()
    {
        _stopped = true;
        _loggedInSeen = false;
        Interlocked.Increment(ref _session);
        MarkOffline();
    }

    /// <summary>
    /// A quest was turned in: a confirming read follows shortly.
    /// </summary>
    public void NoteTurnIn(int questId)
    {
        lock (_gate)
        {
            if (!_quests.Exists(q => q.QuestId == questId))
                return;
            _pendingTurnIns[questId] = 0;
            _notBeforeUtc = _utcNow().AddSeconds(AfterTurnInDelaySeconds);
        }
        _refreshRequested = true;
    }

    /// <summary>
    /// Makes the next <see cref="Poll"/> read regardless of the schedule.
    /// </summary>
    public void RequestRefresh()
    {
        _refreshRequested = true;
    }

    /// <summary>
    /// Reads when a read is due. Safe to call from any thread-pool thread, never from the UI thread. Never throws.
    /// </summary>
    /// <returns>True when a read ran.</returns>
    public bool Poll()
    {
        try
        {
            // The game is only asked after it announced a login: before that every call would log a Flash error.
            if (!LoggedInSeen || !_pass.Wait(0))
                return false;
            try
            {
                if (!IsDue(_utcNow()))
                    return false;
                return ReadPass();
            }
            finally
            {
                _pass.Release();
            }
        }
        catch (Exception ex)
        {
            Report("pass", $"Reading the flags failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// The status of a tracked quest of the current character.
    /// </summary>
    public AvailabilityView GetView(int questId)
    {
        lock (_gate)
        {
            TrackedQuest? quest = _quests.Find(q => q.QuestId == questId);
            QuestAvailabilityState? entry = _state?.Find(questId);
            if (quest is null || entry is null)
                return new(AvailabilityStatus.Unknown, null);
            return AvailabilityEvaluator.Evaluate(quest.Kind, entry.EverRead, entry.Done, entry.LastSeenDoneUtc, entry.LockReason, _clock, _utcNow());
        }
    }

    /// <summary>
    /// Writes Online = false once, when the state of a character is held and was written as online.
    /// </summary>
    public void MarkOffline()
    {
        try
        {
            Snapshot? snapshot;
            lock (_gate)
                snapshot = BeginOffline();
            if (snapshot is not null)
                Write(snapshot);
        }
        catch (Exception ex)
        {
            Report("offline", $"The offline state could not be written: {ex.Message}");
        }
    }

    private bool IsDue(DateTimeOffset now)
    {
        if (now < _notBeforeUtc || now < _loginSeenUtc.AddSeconds(SettleSeconds))
            return false;
        if (!_baselineDone || _refreshRequested)
            return true;
        if (now < _nextReadUtc)
            return false;
        // Only the periodic read waits for a script; the reset-time pass and the turn-in confirmation still run (paced).
        if (_nextReadIsPeriodic && ScriptRunningSafe())
        {
            Report("script", "Periodic availability reads are paused while a script runs.");
            return false;
        }
        return true;
    }

    private bool ScriptRunningSafe()
    {
        try
        {
            return _environment.ScriptRunning;
        }
        catch
        {
            return false;
        }
    }

    // A short pause after every few game calls, so a pass is spread out; false when the pass must stop (logout, dispose).
    private bool Pace(int session)
    {
        if (++_callsSincePause >= PacingEveryCalls)
        {
            _callsSincePause = 0;
            _environment.Sleep(PacingMilliseconds);
        }
        return !Cancelled(session);
    }

    private bool Cancelled(int session)
    {
        return _stopped || !_loggedInSeen || Volatile.Read(ref _session) != session;
    }

    private bool ReadPass()
    {
        int session = Volatile.Read(ref _session);
        AvailabilityPlayer? player = _game.GetPlayer();
        if (player is null || string.IsNullOrWhiteSpace(player.Character) || player.Level <= 0)
            return false;

        // A refresh requested while this pass runs is kept for the next one.
        _refreshRequested = false;
        LastError = null;
        _callsSincePause = 0;
        bool scriptRunning = ScriptRunningSafe();
        AvailabilityOptions options = _store.LoadOptions();
        ResetClock? clock = GetClock(options.ServerZoneId);
        List<TrackedQuest> quests = _store.LoadQuestList().GroupBy(q => q.QuestId).Select(g => g.First()).ToList();
        if (quests.Count == 0)
        {
            Report("list", $"The quest list is empty or unreadable. {_store.LastError}".Trim());
            return false;
        }
        if (!EnsureState(player.Character))
            return false;

        // 1. Load the quests the game does not have yet, in batches, and wait for each batch (bounded).
        DateTimeOffset now = _utcNow();
        List<int> wanted;
        lock (_gate)
            wanted = quests.Where(q => !_untrackedUntil.TryGetValue(q.QuestId, out DateTimeOffset until) || (until <= now && !scriptRunning)).Select(q => q.QuestId).ToList();
        Dictionary<int, AvailabilityLiveQuest> live = new();
        List<int> pending = new();
        foreach (int id in wanted)
        {
            if (_game.TryGetQuest(id, out AvailabilityLiveQuest? quest) && quest is not null)
                live[id] = quest;
            else
                pending.Add(id);
        }
        foreach (int[] batch in pending.Chunk(MaxBatchSize))
        {
            if (Cancelled(session))
                return false;
            _game.LoadQuests(batch);
            _game.WaitForQuests(batch, _loadTimeout);
            _environment.Sleep(PacingMilliseconds);
            if (Cancelled(session))
                return false;
            foreach (int id in batch)
            {
                if (_game.TryGetQuest(id, out AvailabilityLiveQuest? quest) && quest is not null)
                    live[id] = quest;
                else
                    Untrack(id, quests, "never loaded from the game", now);
            }
        }
        foreach (TrackedQuest quest in quests)
        {
            if (live.TryGetValue(quest.QuestId, out AvailabilityLiveQuest? liveQuest) && string.IsNullOrEmpty(liveQuest.Field))
            {
                live.Remove(quest.QuestId);
                Untrack(quest.QuestId, quests, "has no achievement field in the game", now);
            }
        }

        // 2. Read the flags with the string overload: a missing or non-numeric answer is a failed read, never a 0.
        // No lock is held here: every call goes through Flash.
        Dictionary<(string Field, int Index), int?> flags = new();
        Dictionary<int, int?> slotValues = new();
        Dictionary<int, LockReason?> locks = new();
        foreach (TrackedQuest quest in quests)
        {
            if (!live.TryGetValue(quest.QuestId, out AvailabilityLiveQuest? liveQuest))
                continue;
            if (Cancelled(session))
                return false;

            (string, int) key = (liveQuest.Field, liveQuest.Index);
            if (!flags.TryGetValue(key, out int? flag))
            {
                flags[key] = flag = ReadInt("world.getAchievement", liveQuest.Field, liveQuest.Index);
                if (!Pace(session))
                    return false;
            }
            if (flag is null or > 0)
                continue;

            // Not done: the lock comes from the live quest data and the current quest value of the slot.
            int currentSlotValue = 0;
            if (liveQuest.Slot >= 0)
            {
                if (!slotValues.TryGetValue(liveQuest.Slot, out int? slotValue))
                {
                    slotValues[liveQuest.Slot] = slotValue = ReadInt("world.getQuestValue", liveQuest.Slot);
                    if (!Pace(session))
                        return false;
                }
                if (slotValue is null)
                {
                    locks[quest.QuestId] = null;
                    continue;
                }
                currentSlotValue = slotValue.Value;
            }
            locks[quest.QuestId] = AvailabilityEvaluator.ResolveLock(liveQuest.Slot, liveQuest.Value, currentSlotValue, liveQuest.Upgrade, player.IsMember, liveQuest.Level, player.Level);
        }
        if (Cancelled(session))
            return false;

        // 3. Merge into the state held in memory and write it.
        DateTimeOffset readAt = _utcNow();
        List<string> lines = new();
        int failures = 0;
        int successes = 0;
        bool baseline;
        Snapshot? snapshot;
        lock (_gate)
        {
            if (Cancelled(session) || _state is null)
                return false;

            _quests = quests;
            _clock = clock;
            baseline = _baselineDone;
            foreach (TrackedQuest quest in quests)
            {
                if (!live.TryGetValue(quest.QuestId, out AvailabilityLiveQuest? liveQuest))
                    continue;

                QuestAvailabilityState entry = _state.Find(quest.QuestId) ?? AddEntry(_state, quest.QuestId);
                int? flag = flags.GetValueOrDefault((liveQuest.Field, liveQuest.Index));
                if (flag is null)
                {
                    entry.LastReadFailed = true;
                    entry.LastAttemptUtc = readAt;
                    failures++;
                    continue;
                }

                bool nowDone = flag.Value > 0;
                LockReason lockReason = LockReason.None;
                bool lockFailed = false;
                if (!nowDone)
                {
                    LockReason? resolved = locks.GetValueOrDefault(quest.QuestId);
                    if (resolved is null)
                        lockFailed = true;
                    else
                        lockReason = resolved.Value;
                }

                // First-ever read of this quest and its lock could not be read: no previous lock to keep, so the whole quest counts as a failed read
                // (it stays Unknown). With a previous value the flag is stored and the previous lock is kept.
                if (lockFailed && !entry.EverRead)
                {
                    entry.LastReadFailed = true;
                    entry.LastAttemptUtc = readAt;
                    failures++;
                    continue;
                }

                AvailabilityStatus before = AvailabilityEvaluator.Evaluate(quest.Kind, entry.EverRead, entry.Done, entry.LastSeenDoneUtc, entry.LockReason, clock, entry.LastCheckedUtc ?? readAt).Status;

                if (entry.Done && !nowDone && entry.LastSeenDoneUtc is { } seen && entry.LastCheckedUtc is { } previousRead && clock is not null)
                {
                    DateTimeOffset expected = clock.NextReset(quest.Kind, seen);
                    if (expected != DateTimeOffset.MaxValue)
                    {
                        TimeSpan gap = AvailabilityEvaluator.ResetGap(expected, previousRead, readAt);
                        if (gap > TimeSpan.FromMinutes(AvailabilityEvaluator.ResetToleranceMinutes))
                            lines.Add($"Warning: '{quest.Name}' came back at {Describe(readAt, clock)} but the rules expected {Describe(expected, clock)}. Check the server zone ({options.ServerZoneId}).");
                    }
                }

                entry.LastSeenDoneUtc = AvailabilityEvaluator.NextLastSeenDone(quest.Kind, entry.Done, entry.LastSeenDoneUtc, nowDone, readAt, clock);
                entry.Done = nowDone;
                entry.LastCheckedUtc = readAt;
                // LastReadFailed = true together with a fresh Done/LastCheckedUtc means: flag read ok, lock read failed, previous lock kept.
                entry.LastReadFailed = lockFailed;
                entry.LastAttemptUtc = readAt;
                if (!lockFailed)
                    entry.LockReason = lockReason;
                successes++;

                if (_pendingTurnIns.TryGetValue(quest.QuestId, out int attempts))
                {
                    if (nowDone)
                        _pendingTurnIns.Remove(quest.QuestId);
                    else if (attempts + 1 >= MaxTurnInConfirmations)
                    {
                        _pendingTurnIns.Remove(quest.QuestId);
                        lines.Add($"'{quest.Name}' was turned in but its flag ({liveQuest.Field}/{liveQuest.Index}) reads not done; this flag may not be the one the quest sets.");
                    }
                    else
                        _pendingTurnIns[quest.QuestId] = attempts + 1;
                }

                AvailabilityStatus after = AvailabilityEvaluator.Evaluate(quest.Kind, true, entry.Done, entry.LastSeenDoneUtc, entry.LockReason, clock, readAt).Status;
                if (baseline && before == AvailabilityStatus.Done && after == AvailabilityStatus.Available)
                    lines.Add($"'{quest.Name}' is available again.");
            }

            if (failures > 0)
                Report("flags", $"{failures} flag(s) could not be read this time; their previous status is kept.", lines);
            snapshot = BeginOnline(readAt);

            _baselineDone = true;
            (_nextReadUtc, _nextReadIsPeriodic) = NextReadAfter(readAt, clock, successes == 0 && failures > 0, _pendingTurnIns.Count > 0);
        }

        // The file write happens outside _gate.
        Write(snapshot);

        foreach (string line in lines)
            Emit(line);
        return true;
    }

    // The state is held in memory for the whole session after the first successful load. A new one is created only when the file is
    // genuinely absent; an unreadable file is never overwritten. The store and the log sink are never called under _gate.
    private bool EnsureState(string character)
    {
        lock (_gate)
        {
            if (_state is not null && string.Equals(_state.Character, character, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // The state of another character may still be held: it is written offline first.
        MarkOffline();
        CharacterAvailabilityState? loaded = _store.LoadState(character);
        if (loaded is null && _stateFileExists(character))
        {
            lock (_gate)
                _state = null;
            Report("state", $"The saved state of {character} could not be read ({_store.LastError}); nothing is written until it can.");
            return false;
        }

        loaded ??= new() { Character = character };
        loaded.Character = character;
        lock (_gate)
            _state = loaded;
        return true;
    }

    // A copy of the state taken under _gate, with a sequence number: the file write happens later, outside _gate, and an older
    // snapshot must never replace a newer one.
    internal sealed record Snapshot(long Sequence, CharacterAvailabilityState State);

    // Caller holds _gate.
    private Snapshot Capture()
    {
        CharacterAvailabilityState source = _state!;
        CharacterAvailabilityState copy = new()
        {
            FormatVersion = source.FormatVersion,
            Character = source.Character,
            UpdatedUtc = source.UpdatedUtc,
            Online = source.Online,
            ClientProcessId = source.ClientProcessId,
            ClientStartedUtc = source.ClientStartedUtc,
            LastError = source.LastError,
            Quests = source.Quests.Select(q => new QuestAvailabilityState
            {
                QuestId = q.QuestId,
                Done = q.Done,
                LastSeenDoneUtc = q.LastSeenDoneUtc,
                LastCheckedUtc = q.LastCheckedUtc,
                LockReason = q.LockReason,
                LastReadFailed = q.LastReadFailed,
                LastAttemptUtc = q.LastAttemptUtc
            }).ToList()
        };
        return new Snapshot(++_snapshotSequence, copy);
    }

    // Caller holds _gate. Null when there is nothing to write (no state held, or it was not written as online).
    private Snapshot? BeginOffline()
    {
        if (_state is null || !_onlineWritten)
            return null;
        _state.Online = false;
        _state.UpdatedUtc = _utcNow();
        _onlineWritten = false;
        _baselineDone = false;
        return Capture();
    }

    // Caller holds _gate.
    private Snapshot? BeginOnline(DateTimeOffset now)
    {
        if (_state is null)
            return null;
        _state.UpdatedUtc = now;
        _state.Online = true;
        _state.ClientProcessId = _processId;
        _state.ClientStartedUtc = _processStartedUtc;
        _state.LastError = LastError;
        _onlineWritten = true;
        return Capture();
    }

    // Must not be called under _gate. A snapshot older than one already written is dropped.
    internal void Write(Snapshot? snapshot)
    {
        if (snapshot is null)
            return;
        bool ok = true;
        string? error = null;
        lock (_writeLock)
        {
            if (snapshot.Sequence <= _writtenSequence)
                return;
            _writtenSequence = snapshot.Sequence;
            ok = _store.SaveState(snapshot.State);
            if (!ok)
                error = _store.LastError;
        }
        if (!ok)
            Report("write", error ?? "The state file could not be written.");
    }

    // Test seams (the harness links this file): take snapshots without writing them.
    internal Snapshot? TakeOnlineSnapshotForTest(DateTimeOffset now)
    {
        lock (_gate)
            return BeginOnline(now);
    }

    internal Snapshot? TakeOfflineSnapshotForTest()
    {
        lock (_gate)
            return BeginOffline();
    }

    // The second value says whether the next read is a periodic one (paused while a script runs) or a reset-time/confirmation one.
    private static (DateTimeOffset Next, bool Periodic) NextReadAfter(DateTimeOffset now, ResetClock? clock, bool allFailed, bool confirming)
    {
        DateTimeOffset next = now.AddMinutes(RefreshMinutes);
        bool periodic = true;
        if (allFailed)
            next = now.AddSeconds(AllFailedRetrySeconds);
        else if (confirming)
        {
            next = now.AddSeconds(ConfirmRetrySeconds);
            periodic = false;
        }
        if (clock is not null)
        {
            // NextReset answers MaxValue when it has no usable time: no arithmetic on it.
            DateTimeOffset reset = clock.NextReset(ResetKind.Daily, now);
            if (reset != DateTimeOffset.MaxValue && reset.AddSeconds(30) < next)
            {
                next = reset.AddSeconds(30);
                periodic = false;
            }
        }
        return (next, periodic);
    }

    private static QuestAvailabilityState AddEntry(CharacterAvailabilityState state, int questId)
    {
        QuestAvailabilityState entry = new() { QuestId = questId };
        state.Quests.Add(entry);
        return entry;
    }

    // world.getAchievement and world.getQuestValue answer with a number; anything else is a failed read.
    private int? ReadInt(string path, params object[] args)
    {
        try
        {
            string? raw = _game.ReadString(path, args);
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private void Untrack(int questId, List<TrackedQuest> quests, string why, DateTimeOffset now)
    {
        lock (_gate)
            _untrackedUntil[questId] = now.AddMinutes(UntrackedRetryMinutes);
        string name = quests.Find(q => q.QuestId == questId)?.Name ?? "?";
        Report($"untracked-{questId}", $"Quest {questId} ({name}) {why}; it is skipped and not tracked for now.");
    }

    private ResetClock? GetClock(string zoneId)
    {
        if (_clock is not null && string.Equals(_clockZoneId, zoneId, StringComparison.OrdinalIgnoreCase))
            return _clock;

        TimeZoneInfo? zone = ResetClock.ResolveZone(zoneId);
        if (zone is null)
        {
            Report("zone", $"The server zone '{zoneId}' was not found on this PC, so return times are not projected.");
            return null;
        }
        _clockZoneId = zoneId;
        return new ResetClock(zone);
    }

    private static string Describe(DateTimeOffset instant, ResetClock clock)
    {
        return $"{instant.ToLocalTime():yyyy-MM-dd HH:mm} local ({clock.ToServerTime(instant):yyyy-MM-dd HH:mm} server)";
    }

    // Each distinct problem is logged once per session, so a failing read every few minutes does not flood the log.
    // When lines is given the log line is queued there (the caller holds _gate and logs after releasing it).
    private void Report(string key, string message, List<string>? lines = null)
    {
        LastError = message;
        bool first;
        lock (_reported)
            first = _reported.Add(key);
        if (!first)
            return;
        if (lines is not null)
            lines.Add(message);
        else
            Emit(message);
    }

    private void Emit(string message)
    {
        try
        {
            _log($"[Availability] {message}");
        }
        catch
        {
            // A broken log sink must never take the reader down.
        }
    }
}
