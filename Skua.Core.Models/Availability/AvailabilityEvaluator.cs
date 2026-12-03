namespace Skua.Core.Models.Availability;

/// <summary>
/// The outcome of <see cref="AvailabilityEvaluator.Evaluate"/>.
/// </summary>
/// <param name="Status">What is known about the quest.</param>
/// <param name="AvailableAtUtc">
/// The reset instant the status is based on. Unknown: null. Available: null. Locked: null.
/// Done: non-null and in the future, when the quest comes back (null when the last-seen-done time or the server zone is unknown).
/// AvailableExpected: non-null and in the past, the reset that already passed since the last read.
/// <see cref="DateTimeOffset.MaxValue"/> is a sentinel for "no usable time" (see <see cref="ResetClock.NextReset"/>): show it as unknown, never do arithmetic on it.
/// </param>
/// <param name="LockReason">Why a Locked quest cannot be taken (<see cref="Availability.LockReason.None"/> for any other status).</param>
public readonly record struct AvailabilityView(AvailabilityStatus Status, DateTimeOffset? AvailableAtUtc, LockReason LockReason = LockReason.None);

/// <summary>
/// Pure rules that turn the stored reads of a quest into a status, shared by the client and the Manager.
/// </summary>
public static class AvailabilityEvaluator
{
    /// <summary>
    /// The longest distance, in minutes, between an observed flag flip and the expected reset before it is worth a warning.
    /// </summary>
    public const int ResetToleranceMinutes = 10;

    /// <summary>
    /// Why the character cannot take a quest that is not done. Never uses the turn-in check of the game
    /// (it needs the accept-requirement items in the inventory, so it says nothing about availability).
    /// </summary>
    /// <param name="slot">Quest value slot of the quest chain (negative when the quest has no chain).</param>
    /// <param name="value">Quest value the quest asks for; the previous step of the chain must be reached (value - 1).</param>
    /// <param name="currentSlotValue">The quest value of the character in that slot.</param>
    /// <param name="upgrade">Whether the quest is for members only.</param>
    /// <param name="isMember">Whether the character is a member.</param>
    /// <param name="requiredLevel">The level the quest asks for.</param>
    /// <param name="playerLevel">The level of the character.</param>
    /// <returns>The first blocking reason (quest chain, membership, level) or <see cref="LockReason.None"/>.</returns>
    public static LockReason ResolveLock(int slot, int value, int currentSlotValue, bool upgrade, bool isMember, int requiredLevel, int playerLevel)
    {
        if (slot >= 0 && currentSlotValue < value - 1)
            return LockReason.QuestChain;
        if (upgrade && !isMember)
            return LockReason.Membership;
        if (playerLevel < requiredLevel)
            return LockReason.Level;
        return LockReason.None;
    }

    /// <summary>
    /// Status of one quest from its last stored read.
    /// </summary>
    /// <param name="kind">Daily or Weekly.</param>
    /// <param name="everRead">Whether the flag was ever read for this character.</param>
    /// <param name="done">The flag at the last read. The caller must never pass a failed or unreliable read (not logged in, game function error, quest data not loaded): on such a read the store keeps the previous values, because a failed game call is read as 0 and would look like an available quest.</param>
    /// <param name="lastSeenDoneUtc">When the flag was first seen set in its current period.</param>
    /// <param name="lockReason">Why the last read found the quest locked for this character (<see cref="LockReason.None"/> when it is not).</param>
    /// <param name="clock">The reset arithmetic, or <see langword="null"/> when the server zone is unknown (a Done quest then has no return time).</param>
    /// <param name="now">The current instant.</param>
    /// <returns>The status and, for Done, the instant the quest comes back.</returns>
    public static AvailabilityView Evaluate(ResetKind kind, bool everRead, bool done, DateTimeOffset? lastSeenDoneUtc, LockReason lockReason, ResetClock? clock, DateTimeOffset now)
    {
        if (!everRead)
            return new(AvailabilityStatus.Unknown, null);

        if (done)
        {
            if (lastSeenDoneUtc is null || clock is null)
                return new(AvailabilityStatus.Done, null);

            DateTimeOffset next = clock.NextReset(kind, lastSeenDoneUtc.Value);
            return now < next
                ? new(AvailabilityStatus.Done, next)
                : new(AvailabilityStatus.AvailableExpected, next);
        }

        return lockReason != LockReason.None
            ? new(AvailabilityStatus.Locked, null, lockReason)
            : new(AvailabilityStatus.Available, null);
    }

    /// <summary>
    /// The value of LastSeenDoneUtc after a new read.
    /// </summary>
    /// <param name="kind">Daily or Weekly.</param>
    /// <param name="wasDone">The flag at the previous read.</param>
    /// <param name="previousLastSeenDoneUtc">The stored value before this read.</param>
    /// <param name="nowDone">The flag just read.</param>
    /// <param name="readAtUtc">The instant of this read (or of the quest turn-in message).</param>
    /// <param name="clock">The reset arithmetic, or <see langword="null"/> when the server zone is unknown.</param>
    /// <returns>The instant to store.</returns>
    public static DateTimeOffset? NextLastSeenDone(ResetKind kind, bool wasDone, DateTimeOffset? previousLastSeenDoneUtc, bool nowDone, DateTimeOffset readAtUtc, ResetClock? clock)
    {
        if (!nowDone)
            return previousLastSeenDoneUtc;
        if (previousLastSeenDoneUtc is null || !wasDone)
            return readAtUtc;
        if (clock is not null && clock.NextReset(kind, previousLastSeenDoneUtc.Value) <= readAtUtc)
            return readAtUtc;
        return previousLastSeenDoneUtc;
    }

    /// <summary>
    /// How far the expected reset is from the window in which the flag was seen flipping to not done.
    /// </summary>
    /// <param name="expectedResetUtc">The reset the rules predict.</param>
    /// <param name="previousReadUtc">The last read that still said done.</param>
    /// <param name="flipReadUtc">The first read that said not done.</param>
    /// <returns>Zero when the expected reset lies inside the window, otherwise the distance to it.</returns>
    public static TimeSpan ResetGap(DateTimeOffset expectedResetUtc, DateTimeOffset previousReadUtc, DateTimeOffset flipReadUtc)
    {
        if (expectedResetUtc < previousReadUtc)
            return previousReadUtc - expectedResetUtc;
        if (expectedResetUtc > flipReadUtc)
            return expectedResetUtc - flipReadUtc;
        return TimeSpan.Zero;
    }
}
