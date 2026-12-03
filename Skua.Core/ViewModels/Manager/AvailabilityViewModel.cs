using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Models;
using Skua.Core.Models.Availability;
using Skua.Core.Utils;
using System.Diagnostics;

namespace Skua.Core.ViewModels.Manager;

/// <summary>
/// The Availability tab: shows what the clients wrote under %AppData%\Skua\availability. The rules and the
/// wording are in <see cref="AvailabilityPanelBuilder"/>; this class reads the files off the UI thread and moves the result to the screen.
/// What it watches and ticks only runs while the tab is selected; noticing that a quest came back is the job of
/// <see cref="IAvailabilityNotifier"/>, which runs for the whole life of the Manager. The tab only marks rows from its events,
/// and it is the only writer of the options file (through <see cref="IAvailabilityStore.SaveOptions"/>).
/// </summary>
public partial class AvailabilityViewModel : BotControlViewModelBase, IDisposable
{
    private const int DebounceMilliseconds = 500;
    private const int ReloadSeconds = 30;
    private const int SaveDebounceMilliseconds = 400;

    private readonly IAvailabilityStore _store;
    private readonly IDispatcherService _dispatcher;
    private readonly IAvailabilityNotifier _notifier;
    private readonly AvailabilityHighlights _highlights = new();
    private readonly object _saveLock = new();
    private readonly object _lifecycle = new();
    private readonly object _reloadLock = new();
    private readonly Dictionary<int, AvailabilityRowViewModel> _rows = new();
    private Snapshot? _readSnapshot;
    private Snapshot? _snapshot;
    private Dictionary<string, AvailabilityCharacterData> _panels = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private System.Threading.Timer? _periodicTimer;
    private System.Timers.Timer? _secondTimer;
    private System.Threading.Timer? _saveTimer;
    private OptionsDraft? _draft;
    private string? _zoneToSave;
    private string _zoneSavedMessage = string.Empty;
    private bool _loadingOptions;
    private bool _optionsLoaded;
    private string? _selectedKey;
    private string _structureKey = string.Empty;
    private string _agendaKey = string.Empty;
    private long _readSequence;
    private long _appliedSequence;
    private volatile bool _running;
    private bool _disposed;
    private bool _syncingCharacters;
    private int _tickPending;

    public AvailabilityViewModel(IAvailabilityStore store, IDispatcherService dispatcher, IAvailabilityNotifier notifier)
        : base("Availability")
    {
        // Cheap setup only: nothing is read here, so a problem with the files can never stop the Manager from opening.
        _store = store;
        _dispatcher = dispatcher;
        _notifier = notifier;
        _notifier.Returned += OnReturned;
    }

    public RangedObservableCollection<AvailabilityCharacterViewModel> Characters { get; } = new();
    public RangedObservableCollection<AvailabilityGroupViewModel> Groups { get; } = new();
    public RangedObservableCollection<AvailabilityAgendaDayViewModel> Agenda { get; } = new();
    public RangedObservableCollection<AvailabilityGroupOptionViewModel> GroupOptions { get; } = new();
    public IReadOnlyList<AvailabilityZoneChoice> ZoneChoices { get; } = AvailabilityZoneRules.Choices;

    [ObservableProperty]
    private AvailabilityCharacterViewModel? _selectedCharacter;

    [ObservableProperty]
    private bool _hasCharacter;

    // Explains why the panel is empty (no quest list, no character file yet).
    [ObservableProperty]
    private string _emptyMessage = string.Empty;

    [ObservableProperty]
    private string _zoneMessage = string.Empty;

    // A problem with reading or watching the files.
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _nextResetText = string.Empty;

    [ObservableProperty]
    private string _selectedStatusText = string.Empty;

    [ObservableProperty]
    private string _selectedNote = string.Empty;

    // In memory only; nothing is written.
    [ObservableProperty]
    private bool _showOnlyAvailable;

    [ObservableProperty]
    private AvailabilityZoneChoice? _selectedZoneChoice;

    // The id typed under "Other" (also holds the id of the chosen zone).
    [ObservableProperty]
    private string _zoneText = string.Empty;

    [ObservableProperty]
    private bool _zoneEditIsOther;

    // The result of checking or saving the zone, shown under the zone choice.
    [ObservableProperty]
    private string _zoneEditMessage = string.Empty;

    // A failed save of the options.
    [ObservableProperty]
    private string _optionsMessage = string.Empty;

    partial void OnSelectedZoneChoiceChanged(AvailabilityZoneChoice? value)
    {
        if (_loadingOptions || value is null)
            return;

        if (value.Id is null)
        {
            ZoneEditIsOther = true;
            ZoneEditMessage = string.Empty;
            return;
        }

        ZoneEditIsOther = false;
        ZoneText = value.Id;
        ApplyZone();
    }

    partial void OnSelectedCharacterChanged(AvailabilityCharacterViewModel? value)
    {
        if (_syncingCharacters)
            return;

        _selectedKey = value?.Key;
        UpdateNow();
    }

    partial void OnShowOnlyAvailableChanged(bool value)
    {
        UpdateNow();
    }

    // The agenda and the rows of a newly selected character (or a changed filter) are built at once, not at the next tick.
    private void UpdateNow()
    {
        try
        {
            if (_snapshot is null)
                ShowSelected();
            else
                Update(DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Showing the availability data failed: {ex.Message}";
        }
    }

    // The files are watched and the clock runs only while the tab is the one on screen.
    protected override void OnActivated()
    {
        Start();
    }

    protected override void OnDeactivated()
    {
        Stop();
    }

    // Reads the files again now. The client keeps writing by itself every few minutes.
    [RelayCommand]
    private void Refresh()
    {
        Task.Run(ReloadSafe);
    }

    // Checks the typed zone; only a zone this PC knows is saved, anything else is rejected with a message and nothing changes.
    [RelayCommand]
    private void ApplyZone()
    {
        AvailabilityZoneCheck check = AvailabilityZoneRules.Check(ZoneText);
        if (!check.Valid)
        {
            ZoneEditMessage = check.Message;
            return;
        }

        ZoneEditMessage = "Saving...";
        lock (_saveLock)
        {
            _zoneToSave = check.Id;
            _zoneSavedMessage = $"Saved. {check.Message} The tab uses it now; a running Skua client uses it from its next read (within 5 minutes).";
        }
        ScheduleSave();
    }

    [RelayCommand]
    private void ClearHighlights()
    {
        _highlights.Clear();
        UpdateNow();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _notifier.Returned -= OnReturned;
        Stop();
        lock (_saveLock)
        {
            _saveTimer?.Dispose();
            _saveTimer = null;
        }
    }

    // Thread pool (the notifier's thread): moves to the UI thread. Quick and never throws.
    private void OnReturned(AvailabilityReturnNotice notice)
    {
        try
        {
            _dispatcher.Invoke(() => ApplyReturned(notice));
        }
        catch (Exception)
        {
            // The application is closing.
        }
    }

    private void ApplyReturned(AvailabilityReturnNotice notice)
    {
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (AvailabilityReturnedQuest quest in notice.Quests.Where(q => q.Highlight))
                _highlights.Add(notice.CharacterKey, quest.QuestId, now);

            // When the tab is not shown, the marks are drawn when it is shown again.
            if (_running && _snapshot is not null)
                Update(now);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Showing the availability data failed: {ex.Message}";
        }
    }

    // UI thread: remembers what the options look like now and saves it after a short pause (several clicks are one write).
    private void ScheduleSave()
    {
        try
        {
            Dictionary<string, (bool Notify, bool Beep)> groups = GroupOptions.ToDictionary(g => g.Name, g => (g.Notify, g.Beep), StringComparer.OrdinalIgnoreCase);
            lock (_saveLock)
            {
                if (_disposed)
                    return;
                _draft = new OptionsDraft(groups);
                _saveTimer ??= new System.Threading.Timer(_ => SaveOptionsSafe(), null, Timeout.Infinite, Timeout.Infinite);
                _saveTimer.Change(SaveDebounceMilliseconds, Timeout.Infinite);
            }
        }
        catch (Exception ex)
        {
            OptionsMessage = $"The options could not be saved: {ex.Message}";
        }
    }

    private void OnGroupOptionChanged()
    {
        if (!_loadingOptions)
            ScheduleSave();
    }

    // Thread pool: reads the file again, changes only what the user changed and writes it atomically; a write that did not stick is undone on screen.
    private void SaveOptionsSafe()
    {
        OptionsDraft? draft;
        string? zone;
        string zoneMessage;
        lock (_saveLock)
        {
            draft = _draft;
            _draft = null;
            zone = _zoneToSave;
            _zoneToSave = null;
            zoneMessage = _zoneSavedMessage;
        }
        if (draft is null)
            return;

        try
        {
            AvailabilityOptions options = _store.LoadOptions();
            if (zone is not null)
                options.ServerZoneId = zone;
            foreach (KeyValuePair<string, (bool Notify, bool Beep)> group in draft.Groups)
                options.Groups[group.Key] = new AvailabilityGroupOptions { Notify = group.Value.Notify, Beep = group.Value.Beep };

            _store.SaveOptions(options);

            // SaveOptions reports a failure only through LastError: read the file again to know the write stuck.
            AvailabilityOptions saved = _store.LoadOptions();
            if (!SameOptions(options, saved))
            {
                Undo(saved, $"The options could not be saved ({_store.LastError ?? "the file was not changed"}). The previous options are kept.");
                return;
            }

            _dispatcher.Invoke(() =>
            {
                OptionsMessage = string.Empty;
                if (zone is not null)
                    ZoneEditMessage = zoneMessage;
            });
            if (zone is not null)
                ReloadSafe();
        }
        catch (Exception ex)
        {
            try
            {
                Undo(_store.LoadOptions(), $"The options could not be saved: {ex.Message}. The previous options are kept.");
            }
            catch (Exception)
            {
                // The application is closing.
            }
        }
    }

    private void Undo(AvailabilityOptions fromFile, string message)
    {
        _dispatcher.Invoke(() =>
        {
            PopulateOptions(fromFile);
            OptionsMessage = message;
            ZoneEditMessage = string.Empty;
        });
    }

    private static bool SameOptions(AvailabilityOptions wanted, AvailabilityOptions saved)
    {
        if (!string.Equals(wanted.ServerZoneId, saved.ServerZoneId, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (string name in AvailabilityGroups.All)
        {
            AvailabilityGroupOptions a = wanted.ForGroup(name);
            AvailabilityGroupOptions b = saved.ForGroup(name);
            if (a.Notify != b.Notify || a.Beep != b.Beep)
                return false;
        }
        return true;
    }

    // UI thread: puts the options of the file on screen without saving anything.
    private void PopulateOptions(AvailabilityOptions options)
    {
        _loadingOptions = true;
        try
        {
            if (GroupOptions.Count == 0)
            {
                GroupOptions.AddRange(AvailabilityGroups.All.Select(g =>
                {
                    AvailabilityGroupOptions group = options.ForGroup(g);
                    return new AvailabilityGroupOptionViewModel(g, group.Notify, group.Beep, OnGroupOptionChanged);
                }));
            }
            else
            {
                foreach (AvailabilityGroupOptionViewModel item in GroupOptions)
                {
                    AvailabilityGroupOptions group = options.ForGroup(item.Name);
                    item.Load(group.Notify, group.Beep);
                }
            }

            AvailabilityZoneChoice choice = ZoneChoices.FirstOrDefault(c => c.Id is not null && string.Equals(c.Id, options.ServerZoneId, StringComparison.OrdinalIgnoreCase))
                ?? ZoneChoices.First(c => c.Id is null);
            SelectedZoneChoice = choice;
            ZoneText = options.ServerZoneId;
            ZoneEditIsOther = choice.Id is null;
            _optionsLoaded = true;
        }
        finally
        {
            _loadingOptions = false;
        }
    }

    private void Start()
    {
        lock (_lifecycle)
        {
            if (_running || _disposed)
                return;
            _running = true;

            try
            {
                _debounceTimer = new System.Threading.Timer(_ => ReloadSafe(), null, Timeout.Infinite, Timeout.Infinite);
                _periodicTimer = new System.Threading.Timer(_ => ReloadSafe(), null, ReloadSeconds * 1000, ReloadSeconds * 1000);
                _secondTimer = new System.Timers.Timer { Interval = 1000, AutoReset = true };
                _secondTimer.Elapsed += (_, _) => TickSafe();
                _secondTimer.Start();
                EnsureWatcher();
            }
            catch (Exception ex)
            {
                StatusMessage = $"The availability tab could not start its timers: {ex.Message}";
            }
        }

        Task.Run(ReloadSafe);
    }

    private void Stop()
    {
        lock (_lifecycle)
        {
            _running = false;
            DisposeWatcher();
            _secondTimer?.Stop();
            _secondTimer?.Dispose();
            _secondTimer = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            _periodicTimer?.Dispose();
            _periodicTimer = null;
        }
    }

    // Called with the lifecycle lock held, or from a reload (the folder may be created after the tab started).
    private void EnsureWatcher()
    {
        if (_watcher is not null || !_running)
            return;

        try
        {
            if (!Directory.Exists(ClientFileSources.SkuaAvailabilityDIR))
                return;

            FileSystemWatcher watcher = new(ClientFileSources.SkuaAvailabilityDIR, "*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            watcher.Changed += OnFileEvent;
            watcher.Created += OnFileEvent;
            watcher.Deleted += OnFileEvent;
            watcher.Renamed += OnFileEvent;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception)
        {
            // The 30 second re-read still keeps the tab current.
            _watcher = null;
        }
    }

    private void DisposeWatcher()
    {
        FileSystemWatcher? watcher = _watcher;
        _watcher = null;
        if (watcher is null)
            return;

        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch (Exception)
        {
            // Nothing to recover: the watcher is dropped either way.
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        ScheduleReload();
    }

    private void ScheduleReload()
    {
        try
        {
            _debounceTimer?.Change(DebounceMilliseconds, Timeout.Infinite);
        }
        catch (Exception)
        {
            // The timer was disposed because the tab was closed.
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // The watcher is rebuilt by the next read (the buffer overflowed or the folder went away).
        lock (_lifecycle)
        {
            DisposeWatcher();
        }
        ScheduleReload();
    }

    // Thread pool: reads the files, then hands the result to the UI thread.
    private void ReloadSafe()
    {
        if (!_running)
            return;

        try
        {
            Snapshot snapshot;
            lock (_reloadLock)
            {
                snapshot = ReadSnapshot();
                snapshot.Sequence = ++_readSequence;
                _readSnapshot = snapshot;
            }

            lock (_lifecycle)
            {
                EnsureWatcher();
            }

            _dispatcher.Invoke(() => ApplySnapshot(snapshot));
        }
        catch (Exception ex)
        {
            ReportProblem($"Reading the availability files failed: {ex.Message}");
        }
    }

    private Snapshot ReadSnapshot()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Snapshot? previous = _readSnapshot;

        List<TrackedQuest> quests = _store.LoadQuestList();
        // A list that cannot be read for a moment (being replaced) does not empty the tab.
        if (quests.Count == 0 && previous is not null && previous.Quests.Count > 0)
            quests = previous.Quests;

        AvailabilityOptions options = _store.LoadOptions();
        string zoneId = options.ServerZoneId;
        ResetClock? clock = previous is not null && string.Equals(previous.ZoneId, zoneId, StringComparison.OrdinalIgnoreCase)
            ? previous.Clock
            : ResolveClock(zoneId);

        IReadOnlyDictionary<string, CharacterAvailabilityState> before = previous?.States ?? new Dictionary<string, CharacterAvailabilityState>();
        Dictionary<string, CharacterAvailabilityState> states = AvailabilityPanelBuilder.MergeStates(before, _store.ListCharacters(), _store.LoadState);

        Dictionary<string, ProcessProbe> probes = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, CharacterAvailabilityState> pair in states)
        {
            if (AvailabilityPresence.NeedsProbe(pair.Value, now))
                probes[pair.Key] = Probe(pair.Value.ClientProcessId);
        }

        return new Snapshot(quests, states, probes, clock, zoneId, options);
    }

    private static ResetClock? ResolveClock(string zoneId)
    {
        TimeZoneInfo? zone = ResetClock.ResolveZone(zoneId);
        return zone is null ? null : new ResetClock(zone);
    }

    private static ProcessProbe Probe(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            try
            {
                if (process.HasExited)
                    return new(false, null);
                return new(true, new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero));
            }
            catch (Exception)
            {
                // The process runs but its details cannot be read (for example a client started as administrator).
                return new(true, null);
            }
        }
        catch (ArgumentException)
        {
            return new(false, null);
        }
        catch (Exception)
        {
            return new(true, null);
        }
    }

    private void ApplySnapshot(Snapshot snapshot)
    {
        // Two reads can reach the UI thread in reverse order: an older one never replaces a newer one.
        if (!_running || !AvailabilityPanelBuilder.IsNewer(_appliedSequence, snapshot.Sequence))
            return;

        try
        {
            _appliedSequence = snapshot.Sequence;
            _snapshot = snapshot;
            StatusMessage = string.Empty;
            if (!_optionsLoaded)
                PopulateOptions(snapshot.Options);
            ZoneMessage = AvailabilityPanelBuilder.ZoneMessage(snapshot.ZoneId, snapshot.Clock);
            EmptyMessage = AvailabilityPanelBuilder.EmptyMessage(snapshot.Quests.Count, snapshot.States.Count, ClientFileSources.SkuaAvailabilityQuestsFile);
            Update(DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Showing the availability data failed: {ex.Message}";
        }
    }

    // Timer thread: moves to the UI thread, one tick at a time.
    private void TickSafe()
    {
        if (!_running || Interlocked.Exchange(ref _tickPending, 1) == 1)
            return;

        try
        {
            _dispatcher.Invoke(Tick);
        }
        catch (Exception)
        {
            // The application is closing, or the next tick will try again.
        }
        finally
        {
            Interlocked.Exchange(ref _tickPending, 0);
        }
    }

    // UI thread, every second: countdowns and the moment a quest comes back; never reads a file.
    private void Tick()
    {
        if (!_running || _snapshot is null)
            return;

        try
        {
            Update(DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Showing the availability data failed: {ex.Message}";
        }
    }

    private void ReportProblem(string message)
    {
        try
        {
            _dispatcher.Invoke(() => StatusMessage = message);
        }
        catch (Exception)
        {
            // The application is closing.
        }
    }

    // Builds the data of every character at 'now' and puts it on the screen.
    private void Update(DateTimeOffset now)
    {
        Snapshot? snapshot = _snapshot;
        if (snapshot is null)
            return;

        TimeZoneInfo localZone = TimeZoneInfo.Local;
        string selectedKey = ResolveSelectedKey(snapshot);
        // A mark of the character on screen ends 30 seconds after it was shown (the tab being shown, not just selected in memory).
        _highlights.Prune(now, _running ? selectedKey : null);
        Dictionary<string, AvailabilityCharacterData> panels = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, CharacterAvailabilityState> pair in snapshot.States)
        {
            ProcessProbe? probe = snapshot.Probes.TryGetValue(pair.Key, out ProcessProbe found) ? found : null;
            panels[pair.Key] = AvailabilityPanelBuilder.BuildCharacter(pair.Key, pair.Value, snapshot.Quests, snapshot.Clock, localZone, now, probe, string.Equals(pair.Key, selectedKey, StringComparison.OrdinalIgnoreCase), ShowOnlyAvailable);
        }
        _panels = panels;

        NextResetText = AvailabilityPanelBuilder.NextResetText(snapshot.Clock, localZone, now);
        SyncCharacters(snapshot, selectedKey);
        ShowSelected();
    }

    // The selection is kept by file name, in memory only; a character that is gone gives way to the first live (or first) one.
    private string ResolveSelectedKey(Snapshot snapshot)
    {
        if (_selectedKey is not null && snapshot.States.ContainsKey(_selectedKey))
            return _selectedKey;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (KeyValuePair<string, CharacterAvailabilityState> pair in snapshot.States.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            ProcessProbe? probe = snapshot.Probes.TryGetValue(pair.Key, out ProcessProbe found) ? found : null;
            if (AvailabilityPresence.IsRunning(pair.Value, now, probe))
                return pair.Key;
        }
        return snapshot.States.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? string.Empty;
    }

    private void SyncCharacters(Snapshot snapshot, string selectedKey)
    {
        string[] keys = snapshot.States.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        _syncingCharacters = true;
        try
        {
            bool sameKeys = Characters.Count == keys.Length && Characters.Select(c => c.Key).SequenceEqual(keys, StringComparer.OrdinalIgnoreCase);
            if (!sameKeys)
            {
                Characters.Clear();
                Characters.AddRange(keys.Select(k => new AvailabilityCharacterViewModel(_panels[k])));
            }
            else
            {
                foreach (AvailabilityCharacterViewModel character in Characters)
                    character.Apply(_panels[character.Key]);
            }

            foreach (AvailabilityCharacterViewModel character in Characters)
                character.SetReturned(_highlights.CountFor(character.Key));

            AvailabilityCharacterViewModel? selected = Characters.FirstOrDefault(c => string.Equals(c.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
            if (!ReferenceEquals(SelectedCharacter, selected))
                SelectedCharacter = selected;
            _selectedKey = selected?.Key;
        }
        finally
        {
            _syncingCharacters = false;
        }
    }

    // Puts the rows and the agenda of the selected character on the screen; rows are updated in place, not rebuilt, unless the quest set changed.
    private void ShowSelected()
    {
        AvailabilityCharacterData? data = null;
        if (_selectedKey is not null)
            _panels.TryGetValue(_selectedKey, out data);

        HasCharacter = data is not null;
        if (data is null)
        {
            if (Groups.Count > 0)
                Groups.Clear();
            _rows.Clear();
            _structureKey = string.Empty;
            if (Agenda.Count > 0)
                Agenda.Clear();
            _agendaKey = string.Empty;
            SelectedStatusText = string.Empty;
            SelectedNote = string.Empty;
            return;
        }

        SelectedStatusText = data.ConnectionText;
        SelectedNote = data.Note;

        if (data.StructureKey != _structureKey)
        {
            Groups.Clear();
            _rows.Clear();
            List<AvailabilityGroupViewModel> groups = new();
            foreach (AvailabilityGroupData group in data.Groups.Where(g => g.Rows.Count > 0))
            {
                AvailabilityGroupViewModel groupViewModel = new(group.Name);
                List<AvailabilityRowViewModel> rows = new();
                foreach (AvailabilityRowData row in group.Rows)
                {
                    AvailabilityRowViewModel rowViewModel = new(row);
                    rows.Add(rowViewModel);
                    _rows[row.QuestId] = rowViewModel;
                }
                groupViewModel.Rows.AddRange(rows);
                groups.Add(groupViewModel);
            }
            Groups.AddRange(groups);
            _structureKey = data.StructureKey;
        }

        foreach (AvailabilityGroupData group in data.Groups)
        {
            AvailabilityGroupViewModel? groupViewModel = Groups.FirstOrDefault(g => string.Equals(g.Name, group.Name, StringComparison.OrdinalIgnoreCase));
            if (groupViewModel is null)
                continue;

            groupViewModel.Summary = group.Summary;
            foreach (AvailabilityRowData row in group.Rows)
            {
                if (_rows.TryGetValue(row.QuestId, out AvailabilityRowViewModel? rowViewModel))
                {
                    rowViewModel.Apply(row);
                    rowViewModel.IsHighlighted = _highlights.Contains(_selectedKey, row.QuestId);
                }
            }
        }

        if (data.AgendaKey != _agendaKey)
        {
            Agenda.Clear();
            Agenda.AddRange(data.Agenda.Select(d => new AvailabilityAgendaDayViewModel(d)));
            _agendaKey = data.AgendaKey;
        }
    }

    // What one read of the files found. Immutable once built; the UI thread only reads it.
    private sealed class Snapshot
    {
        public Snapshot(List<TrackedQuest> quests, Dictionary<string, CharacterAvailabilityState> states, Dictionary<string, ProcessProbe> probes, ResetClock? clock, string zoneId, AvailabilityOptions options)
        {
            Options = options;
            Quests = quests;
            States = states;
            Probes = probes;
            Clock = clock;
            ZoneId = zoneId;
        }

        public List<TrackedQuest> Quests { get; }
        public Dictionary<string, CharacterAvailabilityState> States { get; }
        public Dictionary<string, ProcessProbe> Probes { get; }
        public long Sequence { get; set; }
        public ResetClock? Clock { get; }
        public string ZoneId { get; }
        public AvailabilityOptions Options { get; }
    }

    // What the options looked like when the user last changed them (the zone travels apart, only when it was changed).
    private sealed record OptionsDraft(Dictionary<string, (bool Notify, bool Beep)> Groups);
}
