using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GeekFan.Core;

namespace GeekFan.Service;

internal static class ServicePaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GeekFan");

    public static string Config => Path.Combine(Root, "config.json");

    public static string Logs => Path.Combine(Root, "logs");

    /// <summary>SYSTEM and Administrators may write; signed-in users may read logs.</summary>
    public static void EnsureDirectories()
    {
        Protect(Directory.CreateDirectory(Root));
        Directory.CreateDirectory(Logs);
    }

    private static void Protect(DirectoryInfo directory)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }
}

internal sealed class ConfigStore(FileLog log)
{
    private static readonly JsonSerializerOptions Options = new(GeekFanProtocol.Json) { WriteIndented = true };

    /// <summary>Never throws: a missing or broken file falls back to defaults and is kept for inspection.</summary>
    public GeekFanConfig Load()
    {
        try
        {
            if (!File.Exists(ServicePaths.Config))
            {
                var defaults = new GeekFanConfig();
                Save(defaults);
                return defaults;
            }
            var config = JsonSerializer.Deserialize<GeekFanConfig>(File.ReadAllText(ServicePaths.Config), Options)
                         ?? throw new InvalidDataException("配置文件为空。");
            var errors = config.Validate();
            if (errors.Count > 0)
                throw new InvalidDataException(string.Join(" ", errors));
            return config;
        }
        catch (Exception ex)
        {
            var kept = Path.Combine(ServicePaths.Root, $"config.invalid-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Move(ServicePaths.Config, kept, overwrite: true); } catch { }
            log.Write($"配置无效，已改用默认值并保留原文件 {Path.GetFileName(kept)}：{ex.Message}");
            var defaults = new GeekFanConfig();
            try { Save(defaults); } catch { }
            return defaults;
        }
    }

    public void Save(GeekFanConfig config)
    {
        var errors = config.Validate();
        if (errors.Count > 0)
            throw new InvalidDataException(string.Join(" ", errors));
        var temporary = ServicePaths.Config + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(config, Options), new UTF8Encoding(false));
        File.Move(temporary, ServicePaths.Config, overwrite: true);
    }
}

/// <summary>Small append-only event log with a single rollover at 2 MB.</summary>
internal sealed class FileLog(string fileName)
{
    private readonly object _sync = new();
    private readonly string _path = Path.Combine(ServicePaths.Logs, fileName);

    public void Write(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
        lock (_sync)
        {
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length > 2 * 1024 * 1024)
                    File.Move(_path, _path + ".1", overwrite: true);
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch
            {
            }
        }
        if (Environment.UserInteractive)
            Console.Write(line);
    }
}

/// <summary>One CSV row per second per day, so control behaviour can be reviewed and tuned later.</summary>
internal sealed class Telemetry
{
    private const string Header =
        "time,mode,state,blocker,cpu_c,gpu_c,cpu_w,gpu_w,filtered_cpu_c,sustained_w,target_rpm,fan1_rpm,fan2_rpm,driver,heavy";
    private DateTimeOffset _last;
    private DateOnly _cleanedOn;

    public void Record(ControllerStatus s, GeekFanConfig config)
    {
        if (!config.TelemetryEnabled || s.Time - _last < TimeSpan.FromSeconds(1))
            return;
        _last = s.Time;
        try
        {
            var day = DateOnly.FromDateTime(s.Time.LocalDateTime);
            var path = Path.Combine(ServicePaths.Logs, $"telemetry-{day:yyyyMMdd}.csv");
            var row = string.Join(',',
                s.Time.ToString("HH:mm:ss"), s.Mode, s.State, s.Blocker,
                F(s.CpuTempC), F(s.GpuTempC), F(s.CpuPowerW), F(s.GpuPowerW),
                F(s.FilteredCpuC), F(s.SustainedPowerW), s.TargetRpm, s.Fan1Rpm, s.Fan2Rpm, s.Driver, s.HeavyLoad ? 1 : 0);
            if (!File.Exists(path))
                File.WriteAllText(path, Header + Environment.NewLine);
            File.AppendAllText(path, row + Environment.NewLine);
            if (_cleanedOn != day)
            {
                _cleanedOn = day;
                Cleanup(day, config.TelemetryRetentionDays);
            }
        }
        catch
        {
        }
    }

    private static void Cleanup(DateOnly today, int keepDays)
    {
        foreach (var file in Directory.EnumerateFiles(ServicePaths.Logs, "telemetry-*.csv"))
        {
            var stamp = Path.GetFileNameWithoutExtension(file)["telemetry-".Length..];
            if (DateOnly.TryParseExact(stamp, "yyyyMMdd", out var day) && day < today.AddDays(-keepDays))
                File.Delete(file);
        }
    }

    private static string F(double? value) =>
        value is { } v ? v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
}
