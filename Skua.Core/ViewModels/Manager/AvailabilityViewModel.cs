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
/// The Availability tab: shows what the clients wrote under %AppData%\Skua\availability. It only reads. The rules and the
/// wording are in <see cref="AvailabilityPanelBuilder"/>; this class reads the files off the UI thread and moves the result to the screen.
/// </summary>
public partial class AvailabilityViewModel : BotControlViewModelBase, IDisposable
{
    private const int DebounceMilliseconds = 500;
    private const int ReloadSeconds = 30;

    private readonly IAvailabilityStore _store;
    private readonly IDispatcherService _dispatcher;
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
    private string? _selectedKey;
    private string _structureKey = string.Empty;
    private string _agendaKey = string.Empty;
    private long _readSequence;
    private long _appliedSequence;
    private volatile bool _running;
    private bool _disposed;
    private bool _syncingCharacters;
    private int _tickPending;

    public AvailabilityViewModel(IAvailabilityStore store, IDispatcherService dispatcher)
        : base("Availability")
    {
        // Cheap setup only: nothing is read here, so a problem with the files can never stop the Manager from opening.
        _store = store;
        _dispatcher = dispatcher;
    }

    public RangedObservableCollection<AvailabilityCharacterViewModel> Characters { get; } = new();
    public RangedObservableCollection<AvailabilityGroupViewModel> Groups { get; } = new();
    public RangedObservableCollection<AvailabilityAgendaDayViewModel> Agenda { get; } = new();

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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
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

        return new Snapshot(quests, states, probes, clock, zoneId);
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
                    rowViewModel.Apply(row);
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
        public Snapshot(List<TrackedQuest> quests, Dictionary<string, CharacterAvailabilityState> states, Dictionary<string, ProcessProbe> probes, ResetClock? clock, string zoneId)
        {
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
    }
}
