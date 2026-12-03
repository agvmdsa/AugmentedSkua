namespace Skua.Core.Utils;

/// <summary>
/// The rows that came back and are still marked in the tab. Pure: time is an argument. A mark ends when the user clicks "Clear highlights",
/// 30 seconds after the character was on screen with the tab shown, or after 30 minutes whatever happens. Not thread safe: UI thread only.
/// </summary>
public sealed class AvailabilityHighlights
{
    public static readonly TimeSpan SeenLifetime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(30);

    private readonly Dictionary<(string Key, int QuestId), Mark> _marks = new();

    public int Count => _marks.Count;

    /// <summary>
    /// Marks one quest of one character (marking it again restarts its life).
    /// </summary>
    public void Add(string characterKey, int questId, DateTimeOffset now)
    {
        _marks[(characterKey.ToLowerInvariant(), questId)] = new Mark(now);
    }

    public bool Contains(string? characterKey, int questId)
    {
        return characterKey is not null && _marks.ContainsKey((characterKey.ToLowerInvariant(), questId));
    }

    public int CountFor(string characterKey)
    {
        string key = characterKey.ToLowerInvariant();
        return _marks.Keys.Count(k => k.Key == key);
    }

    public void Clear()
    {
        _marks.Clear();
    }

    /// <summary>
    /// Ends the marks whose time is up.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <param name="shownCharacterKey">The character on screen while the tab is shown, or null when the tab is not shown (nothing is seen then).</param>
    /// <returns>Whether any mark ended.</returns>
    public bool Prune(DateTimeOffset now, string? shownCharacterKey)
    {
        string? shown = shownCharacterKey?.ToLowerInvariant();
        List<(string Key, int QuestId)> ended = new();
        foreach (KeyValuePair<(string Key, int QuestId), Mark> pair in _marks)
        {
            Mark mark = pair.Value;
            if (shown is not null && mark.SeenUtc is null && pair.Key.Key == shown)
                mark.SeenUtc = now;

            if (now - mark.AddedUtc >= MaxLifetime || (mark.SeenUtc is DateTimeOffset seen && now - seen >= SeenLifetime))
                ended.Add(pair.Key);
        }

        foreach ((string Key, int QuestId) key in ended)
            _marks.Remove(key);
        return ended.Count > 0;
    }

    private sealed class Mark
    {
        public Mark(DateTimeOffset addedUtc)
        {
            AddedUtc = addedUtc;
        }

        public DateTimeOffset AddedUtc { get; }
        public DateTimeOffset? SeenUtc { get; set; }
    }
}
