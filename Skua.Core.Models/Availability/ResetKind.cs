namespace Skua.Core.Models.Availability;

/// <summary>
/// How often a tracked quest comes back.
/// </summary>
public enum ResetKind
{
    /// <summary>
    /// Comes back every day at 00:00 server time.
    /// </summary>
    Daily,

    /// <summary>
    /// Comes back every Friday at 00:00 server time (the Thursday to Friday change).
    /// </summary>
    Weekly
}
