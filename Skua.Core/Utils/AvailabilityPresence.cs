using Skua.Core.Models.Availability;

namespace Skua.Core.Utils;

/// <summary>
/// Decides whether the client that wrote a state file is still running. Pure: the process lookup is the caller's.
/// </summary>
public static class AvailabilityPresence
{
    /// <summary>
    /// The client writes at least every 5 minutes while logged in; a file older than this was not written by a running client.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How far the start time of a process may differ from the one the client wrote before it is another process that reused the id.
    /// </summary>
    public static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether the process must be looked up to decide. When false, the client is closed whatever the process says.
    /// </summary>
    public static bool NeedsProbe(CharacterAvailabilityState state, DateTimeOffset now)
    {
        return state.ClientProcessId > 0;
    }

    /// <summary>
    /// Whether the process that wrote the file is still alive (and is not a later process that reused the id).
    /// </summary>
    public static bool IsAlive(CharacterAvailabilityState state, ProcessProbe? probe)
    {
        if (state.ClientProcessId <= 0 || probe is not ProcessProbe found || !found.Exists)
            return false;

        if (state.ClientStartedUtc is DateTimeOffset written && found.StartedUtc is DateTimeOffset actual)
            return (actual - written).Duration() <= StartTolerance;
        return true;
    }

    /// <summary>
    /// Whether the client is running now.
    /// </summary>
    /// <param name="state">The stored state.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="probe">The process lookup, or null when it was not done.</param>
    public static bool IsRunning(CharacterAvailabilityState state, DateTimeOffset now, ProcessProbe? probe)
    {
        return state.Online && now - state.UpdatedUtc <= StaleAfter && IsAlive(state, probe);
    }

    /// <summary>
    /// The text under the character name.
    /// </summary>
    public static string Describe(CharacterAvailabilityState state, DateTimeOffset now, bool running, ProcessProbe? probe = null)
    {
        string age = AvailabilityText.Age(now - state.UpdatedUtc);
        if (running)
            return $"Client running, updated {age} ago";
        if (!state.Online && IsAlive(state, probe))
            return $"Last seen {age} ago (client open, not logged in)";
        return $"Last seen {age} ago (client closed)";
    }
}
