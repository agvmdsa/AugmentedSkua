namespace Skua.Core.Models.Availability;

/// <summary>
/// What is known about a tracked quest right now.
/// </summary>
public enum AvailabilityStatus
{
    /// <summary>
    /// The flag was never read for this character.
    /// </summary>
    Unknown,

    /// <summary>
    /// Done, and not back before the next reset.
    /// </summary>
    Done,

    /// <summary>
    /// Not done and nothing blocks it.
    /// </summary>
    Available,

    /// <summary>
    /// Not done, but the character cannot take it (level, membership or quest progress).
    /// </summary>
    Locked,

    /// <summary>
    /// The last read said done, a reset has passed since, and no newer read exists (the character was offline).
    /// </summary>
    AvailableExpected
}
