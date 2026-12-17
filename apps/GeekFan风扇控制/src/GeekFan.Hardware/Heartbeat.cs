using System.IO.MemoryMappedFiles;
using GeekFan.Core;

namespace GeekFan.Hardware;

/// <summary>
/// Shared-memory heartbeat between the control loop and its watchdog process.
/// Layout: [0] int64 last beat (UTC ticks) · [8] int32 custom control active · [12] int32 tripped by watchdog.
/// </summary>
public sealed class SharedHeartbeat : IHeartbeat, IDisposable
{
    public const string MapName = @"Global\GeekFan.Heartbeat";
    private const int Size = 16;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;

    private SharedHeartbeat(MemoryMappedFile map)
    {
        _map = map;
        _view = map.CreateViewAccessor(0, Size);
    }

    public static SharedHeartbeat Create() => new(MemoryMappedFile.CreateOrOpen(MapName, Size));

    public static SharedHeartbeat Open() => new(MemoryMappedFile.OpenExisting(MapName));

    public DateTime LastBeatUtc => new(_view.ReadInt64(0), DateTimeKind.Utc);

    public bool Active => _view.ReadInt32(8) != 0;

    public void Beat(bool customControlActive)
    {
        _view.Write(8, customControlActive ? 1 : 0);
        _view.Write(0, DateTime.UtcNow.Ticks);
    }

    public bool ConsumeTripped()
    {
        if (_view.ReadInt32(12) == 0)
            return false;
        _view.Write(12, 0);
        return true;
    }

    /// <summary>Watchdog side: record that firmware control was restored on the loop's behalf.</summary>
    public void MarkTripped()
    {
        _view.Write(8, 0);
        _view.Write(12, 1);
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }
}
