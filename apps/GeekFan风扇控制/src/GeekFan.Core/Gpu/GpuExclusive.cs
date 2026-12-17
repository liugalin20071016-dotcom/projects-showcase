using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeekFan.Core.Gpu;

/// <summary>
/// Per-app GPU choices as Windows stores them (HKCU\Software\Microsoft\DirectX\UserGpuPreferences):
/// value name = full exe path (or a Store app's ID), data = "GpuPreference=1;" plus any other tokens.
/// </summary>
public interface IGpuPreferenceStore
{
    string? Get(string exePath);

    /// <summary>Writes the value, or deletes it when <paramref name="data"/> is null.</summary>
    void Set(string exePath, string? data);
}

public interface IGpuExclusiveStateStore
{
    GpuExclusiveState Load();
    void Save(GpuExclusiveState state);
}

public sealed class GpuExclusiveEntry
{
    /// <summary>Registry value name: exe path, or app ID for Store apps.</summary>
    public string ExePath { get; set; } = string.Empty;

    /// <summary>Process name the user dragged, to show which program a value belongs to.</summary>
    public string ProcessName { get; set; } = string.Empty;

    /// <summary>The registry data before GeekFan touched it; null means there was no value.</summary>
    public string? Previous { get; set; }

    /// <summary>What GeekFan set: 1 = integrated (power saving), 2 = discrete (high performance).</summary>
    public int Preference { get; set; }
}

public sealed class GpuExclusiveState
{
    /// <summary>While on, programs can be moved between GPUs. Everything is temporary.</summary>
    public bool Enabled { get; set; }

    /// <summary>Boot the changes were made in; a different boot means the PC restarted and they must be undone.</summary>
    public string? BootId { get; set; }

    public List<GpuExclusiveEntry> Entries { get; set; } = [];
}

/// <summary>
/// "独显独占": temporary per-program GPU choices. Every value GeekFan writes is recorded with what was
/// there before, and put back exactly when the switch is turned off or after the PC restarts.
/// </summary>
public sealed class GpuExclusive(IGpuPreferenceStore preferences, IGpuExclusiveStateStore stateStore)
{
    public const int Integrated = 1;
    public const int Discrete = 2;

    public GpuExclusiveState State { get; private set; } = stateStore.Load();

    public void SetEnabled(bool enabled, string bootId)
    {
        State.Enabled = enabled;
        State.BootId = bootId;
        stateStore.Save(State);
    }

    /// <summary>Points one program at a GPU. The original value is recorded the first time it is touched.</summary>
    public void Apply(string key, string processName, int preference, string bootId)
    {
        var entry = Find(key);
        if (entry is null)
        {
            entry = new GpuExclusiveEntry { ExePath = key, ProcessName = processName, Previous = preferences.Get(key) };
            State.Entries.Add(entry);
        }
        entry.Preference = preference;
        State.BootId = bootId;
        // Record the original before writing, so a crash half way can still be undone.
        stateStore.Save(State);
        preferences.Set(key, WithGpuPreference(preferences.Get(key), preference));
    }

    /// <summary>Puts every touched value back; other tokens Windows wrote meanwhile are kept. Returns the process names.</summary>
    public IReadOnlyList<string> RestoreAll()
    {
        var names = new List<string>();
        foreach (var entry in State.Entries)
        {
            var current = preferences.Get(entry.ExePath);
            var data = WithGpuPreference(current, ReadGpuPreference(entry.Previous));
            if (data != current)
                preferences.Set(entry.ExePath, data);
            if (!names.Contains(entry.ProcessName, StringComparer.OrdinalIgnoreCase))
                names.Add(entry.ProcessName);
        }
        State.Entries.Clear();
        State.Enabled = false;
        stateStore.Save(State);
        return names;
    }

    /// <summary>After a restart nothing should stay changed: undo everything left from the previous boot.</summary>
    public bool ResetIfRebooted(string bootId)
    {
        if (State.BootId is null || State.BootId == bootId || (State.Entries.Count == 0 && !State.Enabled))
            return false;
        RestoreAll();
        State.BootId = bootId;
        stateStore.Save(State);
        return true;
    }

    /// <summary>The GPU GeekFan set for a program (by process name), or null when it was not touched.</summary>
    public int? TargetOf(string processName) =>
        State.Entries.LastOrDefault(e => string.Equals(e.ProcessName, processName, StringComparison.OrdinalIgnoreCase))?.Preference;

    private GpuExclusiveEntry? Find(string key) =>
        State.Entries.Find(e => string.Equals(e.ExePath, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the GpuPreference token ("GpuPreference=2;" → 2); null when absent or unreadable.</summary>
    public static int? ReadGpuPreference(string? data)
    {
        foreach (var (key, value) in Tokens(data))
        {
            if (key.Equals("GpuPreference", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out var preference))
                return preference;
        }
        return null;
    }

    /// <summary>
    /// Sets (or with null removes) the GpuPreference token and keeps every other token in order.
    /// Returns null when nothing is left, meaning the registry value should be deleted.
    /// </summary>
    public static string? WithGpuPreference(string? data, int? preference)
    {
        var tokens = Tokens(data).Where(t => !t.Key.Equals("GpuPreference", StringComparison.OrdinalIgnoreCase)).ToList();
        if (preference is { } p)
            tokens.Insert(0, ("GpuPreference", p.ToString()));
        return tokens.Count == 0 ? null : string.Concat(tokens.Select(t => $"{t.Key}={t.Value};"));
    }

    private static IEnumerable<(string Key, string Value)> Tokens(string? data)
    {
        if (string.IsNullOrEmpty(data))
            yield break;
        foreach (var part in data.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            yield return eq < 0 ? (part, string.Empty) : (part[..eq].Trim(), part[(eq + 1)..].Trim());
        }
    }
}

/// <summary>Keeps the switch state in a small JSON file next to the user's other GeekFan data.</summary>
public sealed class JsonGpuExclusiveStateStore(string path) : IGpuExclusiveStateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public GpuExclusiveState Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<GpuExclusiveState>(File.ReadAllText(path), Options) ?? new GpuExclusiveState()
                : new GpuExclusiveState();
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection rather than silently losing the recorded originals.
            File.Copy(path, path + ".bad", overwrite: true);
            return new GpuExclusiveState();
        }
    }

    public void Save(GpuExclusiveState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Options));
        File.Move(temp, path, overwrite: true);
    }
}
