using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Models.Availability;
using Skua.Core.Models.Quests;
using System.Diagnostics;

namespace Skua.Core.Services;

/// <summary>
/// The Flash, messenger and timer side of the availability writer. The decisions are in <see cref="AvailabilityTracker"/>.
/// Flash is only called from thread-pool threads, never from a messenger handler or the UI thread.
/// </summary>
public class AvailabilityService : IAvailabilityService
{
    // The timer only decides whether a read is due; a read itself runs at most every few minutes.
    private const int TickMilliseconds = 15000;

    private readonly AvailabilityTracker _tracker;
    private Timer? _timer;
    private volatile bool _disposed;

    public AvailabilityService(IScriptPlayer player, IFlashUtil flash, IScriptQuest quests, IScriptManager scripts, ILogService logger, IAvailabilityStore store)
    {
        using Process process = Process.GetCurrentProcess();
        DateTimeOffset? started = null;
        try
        {
            started = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch
        {
            // The start time is only a liveness hint for the Manager.
        }

        _tracker = new AvailabilityTracker(
            new FlashAvailabilityGame(player, flash, quests, () => _disposed || !_tracker!.LoggedInSeen),
            new ClientEnvironment(scripts),
            store,
            character => File.Exists(Path.Combine(ClientFileSources.SkuaAvailabilityDIR, AvailabilityStore.SanitizeFileName(character) + ".json")),
            logger.ScriptLog,
            () => DateTimeOffset.UtcNow,
            process.Id,
            started);
    }

    public bool IsRunning => _timer is not null;

    public string? LastError => _tracker.LastError;

    public void Start()
    {
        if (_timer is not null || _disposed)
            return;

        StrongReferenceMessenger.Default.Register<AvailabilityService, LoginMessage, int>(this, (int)MessageChannels.GameEvents, OnLogin);
        StrongReferenceMessenger.Default.Register<AvailabilityService, LogoutMessage, int>(this, (int)MessageChannels.GameEvents, OnLogout);
        StrongReferenceMessenger.Default.Register<AvailabilityService, QuestTurninMessage, int>(this, (int)MessageChannels.GameEvents, OnQuestTurnIn);
        _timer = new Timer(_ => Tick(), null, TickMilliseconds, TickMilliseconds);
    }

    public Task RefreshAsync()
    {
        return Task.Run(() =>
        {
            _tracker.RequestRefresh();
            Tick();
        });
    }

    public AvailabilityStatus GetStatus(int questId)
    {
        return _tracker.GetView(questId).Status;
    }

    public bool IsAvailable(int questId)
    {
        return GetStatus(questId) is AvailabilityStatus.Available or AvailabilityStatus.AvailableExpected;
    }

    public DateTimeOffset? NextAvailable(int questId)
    {
        AvailabilityView view = _tracker.GetView(questId);
        DateTimeOffset? at = view.AvailableAtUtc == DateTimeOffset.MaxValue ? null : view.AvailableAtUtc;
        return view.Status switch
        {
            AvailabilityStatus.Done => at,
            AvailabilityStatus.Available or AvailabilityStatus.AvailableExpected => at ?? DateTimeOffset.UtcNow,
            _ => null
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _timer?.Dispose();
        _timer = null;
        StrongReferenceMessenger.Default.UnregisterAll(this);
        _tracker.Stop();
    }

    // The handlers run on the game packet thread: they only note the event, the file write and every Flash call run on the pool.
    private static void OnLogin(AvailabilityService recipient, LoginMessage message)
    {
        recipient._tracker.NoteLogin();
    }

    // The logged-in flag and the session counter change here, synchronously, so a late logout never cancels a quick re-login;
    // only the file write runs on the pool (and is skipped when a newer session started).
    private static void OnLogout(AvailabilityService recipient, LogoutMessage message)
    {
        int session = recipient._tracker.NoteLogoutNow();
        Task.Run(() =>
        {
            try
            {
                recipient._tracker.MarkOfflineIfStill(session);
            }
            catch
            {
                // The tracker reports its own problems.
            }
        });
    }

    private static void OnQuestTurnIn(AvailabilityService recipient, QuestTurninMessage message)
    {
        recipient._tracker.NoteTurnIn(message.QuestID);
    }

    // Runs on a timer thread (thread pool). The tracker never throws; this guard is for the process: an unhandled exception here would end it.
    private void Tick()
    {
        try
        {
            if (!_disposed)
                _tracker.Poll();
        }
        catch
        {
            // Nothing to do: the tracker reports its own problems.
        }
    }

    private sealed class ClientEnvironment : IAvailabilityEnvironment
    {
        private readonly IScriptManager _scripts;

        public ClientEnvironment(IScriptManager scripts)
        {
            _scripts = scripts;
        }

        public bool ScriptRunning => _scripts.ScriptRunning;

        public void Sleep(int milliseconds)
        {
            Thread.Sleep(milliseconds);
        }
    }

    private sealed class FlashAvailabilityGame : IAvailabilityGame
    {
        private readonly IScriptPlayer _player;
        private readonly IFlashUtil _flash;
        private readonly IScriptQuest _quests;
        private readonly Func<bool> _abort;

        public FlashAvailabilityGame(IScriptPlayer player, IFlashUtil flash, IScriptQuest quests, Func<bool> abort)
        {
            _player = player;
            _flash = flash;
            _quests = quests;
            _abort = abort;
        }

        public AvailabilityPlayer? GetPlayer()
        {
            if (!_player.LoggedIn || !_flash.IsWorldLoaded || _flash.IsNull("world.myAvatar") || !_player.Playing)
                return null;
            return new(_player.Username, _player.Level, _player.IsMember);
        }

        public void LoadQuests(int[] ids)
        {
            _quests.Load(ids);
        }

        // Polls the quest tree on a pool thread with a pause; EnsureLoad would block about 20 s per unknown id.
        public bool WaitForQuests(int[] ids, TimeSpan timeout)
        {
            DateTime end = DateTime.UtcNow + timeout;
            while (true)
            {
                if (ids.All(id => _quests.TryGetQuest(id, out _)))
                    return true;
                if (_abort() || DateTime.UtcNow >= end)
                    return false;
                Thread.Sleep(250);
            }
        }

        public bool TryGetQuest(int id, out AvailabilityLiveQuest? quest)
        {
            if (_quests.TryGetQuest(id, out Quest? live) && live is not null)
            {
                quest = new(live.Field ?? string.Empty, live.Index, live.Slot, live.Value, live.Level, live.Upgrade);
                return true;
            }
            quest = null;
            return false;
        }

        public string? ReadString(string path, params object[] args)
        {
            return _flash.CallGameFunction(path, args);
        }
    }
}
