using Skua.Core.Models.Availability;

namespace Skua.Core.Interfaces.Services;

/// <summary>
/// Watches the availability files for the whole life of the Manager (whichever tab is shown, window minimized or in the tray)
/// and announces quests that came back. It never writes anything.
/// </summary>
public interface IAvailabilityNotifier : IDisposable
{
    /// <summary>
    /// Raised on a thread-pool thread when quests came back for a character, once per character per pass.
    /// Handlers must be quick and must not throw; a handler that does is ignored.
    /// </summary>
    event Action<AvailabilityReturnNotice>? Returned;

    /// <summary>
    /// Whether the watching has been started.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Starts watching. Cheap and never throws; the first pass only records the current state and announces nothing.
    /// </summary>
    void Start();
}
