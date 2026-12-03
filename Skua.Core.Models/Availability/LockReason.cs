namespace Skua.Core.Models.Availability;

/// <summary>
/// Why a quest that is not done cannot be taken by the character.
/// </summary>
public enum LockReason
{
    /// <summary>
    /// Nothing blocks the quest.
    /// </summary>
    None,

    /// <summary>
    /// The quest chain has not reached this quest (the quest value of its slot is too low).
    /// </summary>
    QuestChain,

    /// <summary>
    /// The quest is for members only and the character is not a member.
    /// </summary>
    Membership,

    /// <summary>
    /// The character level is lower than the level the quest asks for.
    /// </summary>
    Level
}
