using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Models;
using Skua.Core.Models.Availability;
using Skua.Core.Utils;

namespace Skua.Core.Services;

/// <summary>
/// The Manager-level watcher of the availability files. It runs from the start of the Manager, not from the tab, so a quest that
/// comes back is announced with another tab selected, the window minimized or the Manager in the tray. It reads the same files and
/// uses the same <see cref="AvailabilityPanelBuilder"/> as the tab (no second copy of the status rules); the decision of what counts
/// as "came back" is <see cref="AvailabilityTransitionDetector"/>. It never writes a file and never throws out of a callback.
/// </summary>
public class AvailabilityNotifier : IAvailabilityNotifier
{
    private const int DebounceMilliseconds = 1000;
    private const int PassSeconds = 45;

    private readonly IAvailabilityStore _store;
    private readonly ISoundService _sound;
    private readonly AvailabilityTransitionDetector _detector = new();
    private readonly object _lifecycle = new();
    private int _passRunning;
    private bool _started;
    private bool _disposed;
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private System.Threading.Timer? _periodicTimer;
    private Dictionary<string, CharacterAvailabilityState> _states = new(StringComparer.OrdinalIgnoreCase);

    public AvailabilityNotifier(IAvailabilityStore store, ISoundService sound)
    {
        // Nothing is read here: a problem with the files can never stop the Manager from opening.
        _store = store;
        _sound = sound;
    }

    public event Action<AvailabilityReturnNotice>? Returned;

    public bool IsRunning => _started && !_disposed;

    public void Start()
    {
        try
        {
            lock (_lifecycle)
            {
                if (_started || _disposed)
                    return;
                _started = true;

                _debounceTimer = new System.Threading.Timer(_ => PassSafe(), null, Timeout.Infinite, Timeout.Infinite);
                // The first pass is the baseline: it records what the files say now and announces nothing.
                _periodicTimer = new System.Threading.Timer(_ => PassSafe(), null, 1000, PassSeconds * 1000);
                EnsureWatcher();
            }
        }
        catch (Exception)
        {
            // Without the timers there is no notification, but the Manager opens all the same.
        }
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed)
                return;
            _disposed = true;
            DisposeWatcher();
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            _periodicTimer?.Dispose();
            _periodicTimer = null;
        }
    }

    // Called with the lifecycle lock held or from a pass (the folder may be created after the Manager started).
    private void EnsureWatcher()
    {
        if (_watcher is not null || _disposed)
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
            // The periodic pass still keeps it current.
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
            // Dropped either way.
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        Schedule();
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        try
        {
            lock (_lifecycle)
            {
                DisposeWatcher();
            }
        }
        catch (Exception)
        {
            // Rebuilt by the next pass.
        }
        Schedule();
    }

    private void Schedule()
    {
        try
        {
            _debounceTimer?.Change(DebounceMilliseconds, Timeout.Infinite);
        }
        catch (Exception)
        {
            // Disposed.
        }
    }

    // Thread pool. One pass at a time; whatever goes wrong is swallowed and the next pass tries again.
    private void PassSafe()
    {
        if (_disposed || Interlocked.Exchange(ref _passRunning, 1) == 1)
            return;

        try
        {
            IReadOnlyList<AvailabilityReturnNotice> notices = Pass();
            bool beep = false;
            foreach (AvailabilityReturnNotice notice in notices)
            {
                beep |= notice.Beep;
                Raise(notice);
            }

            // One beep per pass, off this thread: Console.Beep blocks.
            if (beep)
                Task.Run(BeepSafe);
        }
        catch (Exception)
        {
            // Nothing to report in the Manager: a Manager without ILogService, and the tab shows its own read problems.
        }
        finally
        {
            Interlocked.Exchange(ref _passRunning, 0);
        }
    }

    private IReadOnlyList<AvailabilityReturnNotice> Pass()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<TrackedQuest> quests = _store.LoadQuestList();
        AvailabilityOptions options = _store.LoadOptions();
        TimeZoneInfo? zone = ResetClock.ResolveZone(options.ServerZoneId);
        ResetClock? clock = zone is null ? null : new ResetClock(zone);

        lock (_lifecycle)
            EnsureWatcher();

        // A file that cannot be read for a moment keeps what was seen before.
        _states = AvailabilityPanelBuilder.MergeStates(_states, _store.ListCharacters(), _store.LoadState);
        if (quests.Count == 0)
            return Array.Empty<AvailabilityReturnNotice>();

        TimeZoneInfo localZone = TimeZoneInfo.Local;
        List<AvailabilityCharacterObservation> characters = new();
        foreach (KeyValuePair<string, CharacterAvailabilityState> pair in _states)
        {
            AvailabilityCharacterData data = AvailabilityPanelBuilder.BuildCharacter(pair.Key, pair.Value, quests, clock, localZone, now, null, false);
            List<AvailabilityQuestObservation> rows = data.Groups
                .SelectMany(g => g.Rows)
                .Select(r => new AvailabilityQuestObservation(r.QuestId, r.Name, r.Group, r.Status, r.AvailableAtUtc, r.IsStale))
                .ToList();
            characters.Add(new AvailabilityCharacterObservation(pair.Key, data.Name, rows));
        }

        string zoneKey = clock is null ? "(unknown)" : options.ServerZoneId.Trim().ToLowerInvariant();
        return _detector.Observe(characters, zoneKey, options, now);
    }

    private void Raise(AvailabilityReturnNotice notice)
    {
        Action<AvailabilityReturnNotice>? handlers = Returned;
        if (handlers is null)
            return;

        foreach (Action<AvailabilityReturnNotice> handler in handlers.GetInvocationList().Cast<Action<AvailabilityReturnNotice>>())
        {
            try
            {
                handler(notice);
            }
            catch (Exception)
            {
                // A faulty listener must not stop the others.
            }
        }
    }

    private void BeepSafe()
    {
        try
        {
            _sound.Beep();
        }
        catch (Exception)
        {
            // No sound device or no console: the highlight still shows.
        }
    }
}
