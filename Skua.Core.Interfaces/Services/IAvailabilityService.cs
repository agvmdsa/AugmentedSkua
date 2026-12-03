using Skua.Core.Models.Availability;

namespace Skua.Core.Interfaces.Services;

/// <summary>
/// Tracks, for the logged-in character, which daily and weekly quests are done and when they come back.
/// It only reads game flags; it never changes the game.
/// </summary>
public interface IAvailabilityService : IDisposable
{
    /// <summary>
    /// Whether the background reading has been started.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// The last problem found (unknown zone, unreadable quest list, failed flag reads), or null.
    /// </summary>
    string? LastError { get; }

    /// <summary>
    /// Starts reading in the background: after login, after a quest turn-in, every few minutes and at the next reset.
    /// </summary>
    void Start();

    /// <summary>
    /// Reads the flags now (does nothing while logged out).
    /// </summary>
    /// <returns>A task that completes when the read ended.</returns>
    Task RefreshAsync();

    /// <summary>
    /// The status of one tracked quest for the current character.
    /// </summary>
    /// <param name="questId">The quest ID.</param>
    /// <returns>The status; Unknown when the quest is not tracked or was never read.</returns>
    AvailabilityStatus GetStatus(int questId);

    /// <summary>
    /// Whether the quest can be done now (Available, or AvailableExpected).
    /// </summary>
    /// <param name="questId">The quest ID.</param>
    /// <returns>True when it can be done now.</returns>
    bool IsAvailable(int questId);

    /// <summary>
    /// When the quest can next be done.
    /// </summary>
    /// <param name="questId">The quest ID.</param>
    /// <returns>The instant (now or earlier when already available), or null when unknown or locked.</returns>
    DateTimeOffset? NextAvailable(int questId);
}
