using Newtonsoft.Json;
using Skua.Core.Interfaces.Services;
using Skua.Core.Models;
using Skua.Core.Models.Availability;

namespace Skua.Core.Services;

public class AvailabilityStore : IAvailabilityStore
{
    private const long MaxFileBytes = 5 * 1024 * 1024;
    private const int MaxFileNameLength = 100;
    private static readonly string[] _reservedDeviceNames = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    private readonly JsonSerializerSettings _writeSettings = new() { Formatting = Formatting.Indented };
    private readonly object _writeLock = new();

    public string? LastError { get; private set; }

    public List<TrackedQuest> LoadQuestList()
    {
        List<TrackedQuest>? list = ReadJson<List<TrackedQuest>>(ClientFileSources.SkuaAvailabilityQuestsFile);
        return list is null ? new() : list.Where(q => q is not null).ToList();
    }

    public AvailabilityOptions LoadOptions()
    {
        AvailabilityOptions options = ReadJson<AvailabilityOptions>(ClientFileSources.SkuaAvailabilityOptionsFile) ?? new();
        if (string.IsNullOrWhiteSpace(options.ServerZoneId))
            options.ServerZoneId = ResetClock.DefaultServerZoneId;
        options.Groups ??= new(StringComparer.OrdinalIgnoreCase);
        return options;
    }

    public void SaveOptions(AvailabilityOptions options)
    {
        WriteJson(ClientFileSources.SkuaAvailabilityOptionsFile, options);
    }

    public IReadOnlyList<string> ListCharacters()
    {
        try
        {
            if (!Directory.Exists(ClientFileSources.SkuaAvailabilityDIR))
                return Array.Empty<string>();

            return Directory.EnumerateFiles(ClientFileSources.SkuaAvailabilityDIR, "*.json")
                .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .Where(n => !string.IsNullOrEmpty(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            LastError = $"The availability folder could not be listed: {ex.Message}";
            return Array.Empty<string>();
        }
    }

    public CharacterAvailabilityState? LoadState(string character)
    {
        if (string.IsNullOrWhiteSpace(character))
            return null;

        CharacterAvailabilityState? state = ReadJson<CharacterAvailabilityState>(StatePath(character));
        if (state is null)
            return null;

        state.Quests = state.Quests is null ? new() : state.Quests.Where(q => q is not null).ToList();
        return state;
    }

    public bool SaveState(CharacterAvailabilityState state)
    {
        if (state is null || string.IsNullOrWhiteSpace(state.Character))
        {
            LastError = "A state without a character name cannot be written.";
            return false;
        }

        string path = StatePath(state.Character);

        // Two names can map to one file (names are sanitised): never replace the state of another character.
        string? existing = File.Exists(path) ? ReadJson<CharacterAvailabilityState>(path)?.Character : null;
        if (!string.IsNullOrEmpty(existing) && !string.Equals(existing, state.Character, StringComparison.OrdinalIgnoreCase))
        {
            LastError = $"{Path.GetFileName(path)} belongs to character '{existing}', not '{state.Character}': not written.";
            return false;
        }

        return WriteJson(path, state);
    }

    private static string StatePath(string character)
    {
        return Path.Combine(ClientFileSources.SkuaAvailabilityDIR, SanitizeFileName(character) + ".json");
    }

    // Deterministic and idempotent (sanitising a sanitised name changes nothing), so the names ListCharacters returns
    // lead back to the same file. Invalid characters become '_', trailing dots and spaces are dropped (Windows ignores them),
    // a Windows device name (con, nul, com1 ... with or without extension) gets a '_' prefix, the length is capped.
    internal static string SanitizeFileName(string character)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string name = new(character.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
        if (name.Length > MaxFileNameLength)
            name = name[..MaxFileNameLength];
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0)
            return "_";

        int dot = name.IndexOf('.');
        string stem = (dot >= 0 ? name[..dot] : name).TrimEnd(' ');
        if (Array.Exists(_reservedDeviceNames, r => string.Equals(r, stem, StringComparison.OrdinalIgnoreCase)))
            name = "_" + name;
        return name;
    }

    // Windows reports a target held open by a reader (no FileShare.Delete) as access denied as often as a sharing violation.
    internal static bool IsRetryable(Exception ex)
    {
        return ex is IOException || ex is UnauthorizedAccessException;
    }

    // The other process may be replacing the file at this moment: open it shared and retry a few times.
    private T? ReadJson<T>(string path) where T : class
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                if (new FileInfo(path).Length > MaxFileBytes)
                {
                    LastError = $"{Path.GetFileName(path)} is larger than {MaxFileBytes / (1024 * 1024)} MB and was not read.";
                    return null;
                }

                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader = new(stream);
                using JsonTextReader json = new(reader);
                return JsonSerializer.CreateDefault().Deserialize<T>(json);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (IOException)
            {
                Thread.Sleep(50 * (attempt + 1));
            }
            catch (JsonException ex)
            {
                LastError = $"{Path.GetFileName(path)} is not valid JSON: {ex.Message}";
                return null;
            }
            catch (Exception ex)
            {
                LastError = $"{Path.GetFileName(path)} cannot be read: {ex.Message}";
                return null;
            }
        }
        LastError = $"{Path.GetFileName(path)} is busy and could not be read.";
        return null;
    }

    // Temporary file first, then a move over the real one, so a reader never sees a half-written file.
    // The temporary name is unique, so two processes writing the same file never share it.
    private bool WriteJson(string path, object value)
    {
        lock (_writeLock)
        {
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp, JsonConvert.SerializeObject(value, _writeSettings));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(temp, path, overwrite: true);
                        return true;
                    }
                    catch (Exception ex) when (IsRetryable(ex) && attempt < 4)
                    {
                        Thread.Sleep(100);
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = $"{Path.GetFileName(path)} could not be written: {ex.Message}";
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // ignored
                }
                return false;
            }
        }
    }
}
