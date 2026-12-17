using System.Globalization;
using GeekFan.Core;
using GeekFan.Core.Policy;

namespace GeekFan.Tests;

/// <summary>
/// Regression tests on real sensor logs recorded on the target laptop (2026-10-10).
/// They replay the inputs open-loop: good for response and noise checks, not for absolute temperatures.
/// </summary>
public class ReplayTests
{
    private sealed record Row(double T, string Phase, double? Cpu, double? Gpu, double? CpuW, double? GpuW, double? Fan);

    private static List<Row> Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", name);
        var lines = File.ReadAllLines(path);
        var header = lines[0].Split(',');
        int Col(string column) => Array.IndexOf(header, column);
        double? Num(string[] cells, int index) =>
            index >= 0 && double.TryParse(cells[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        var (t, phase, cpu, gpu, cpuW, gpuW, fan) =
            (Col("t_s"), Col("phase"), Col("cpu_pkg_c"), Col("gpu_c"), Col("cpu_pkg_w"), Col("gpu_w"), Col("fan1_rpm"));
        return lines.Skip(1)
            .Select(line => line.Split(','))
            .Select(c => new Row(Num(c, t)!.Value, c[phase], Num(c, cpu), Num(c, gpu), Num(c, cpuW), Num(c, gpuW), Num(c, fan)))
            .ToList();
    }

    private static List<(Row Row, int Target)> Replay(List<Row> rows)
    {
        var policy = new FanPolicy(new PolicySettings());
        var start = DateTimeOffset.UnixEpoch;
        policy.Seed((int)(rows.First(r => r.Fan is not null).Fan ?? 2500), start);
        return rows
            .Select(r => (r, policy.Evaluate(new SensorReading(r.Cpu, r.Gpu, r.CpuW, r.GpuW), start.AddSeconds(r.T)).TargetRpm))
            .ToList();
    }

    [Theory]
    [InlineData("stress-gfc.csv")]
    [InlineData("stress-lenovo.csv")]
    public void Stress_load_reaches_5000_rpm_within_six_seconds(string file)
    {
        var replay = Replay(Load(file));
        var loadStart = replay.First(x => x.Row.Phase == "load").Row.T;
        var reached = replay.First(x => x.Row.Phase == "load" && x.Target >= 5000).Row.T - loadStart;
        Assert.InRange(reached, 0, 6);
    }

    [Theory]
    [InlineData("stress-gfc.csv")]
    [InlineData("stress-lenovo.csv")]
    public void Fan_is_back_below_3000_rpm_within_75_seconds_after_load(string file)
    {
        var replay = Replay(Load(file));
        var coolStart = replay.First(x => x.Row.Phase == "cooldown").Row.T;
        var settled = replay.First(x => x.Row.Phase == "cooldown" && x.Target <= 3000).Row.T - coolStart;
        Assert.InRange(settled, 15, 75);
    }

    [Fact]
    public void Daily_use_stays_calm()
    {
        var replay = Replay(Load("daily-gfc.csv"));
        var targets = replay.Select(x => x.Target).ToArray();
        Assert.True(targets.Max() <= 4000, $"max {targets.Max()}");

        // No surge: a rise of 300 RPM or more that is undone within five seconds.
        for (var i = 0; i < targets.Length; i++)
        {
            var window = targets.Skip(i).Take(10).ToArray();
            var surged = window.Max() - targets[i] >= 300 && window[^1] - targets[i] < 150;
            Assert.False(surged, $"surge at sample {i}");
        }

        var upward = targets.Zip(targets.Skip(1), (a, b) => Math.Max(0, b - a)).Sum();
        Assert.True(upward <= 2500, $"upward movement {upward} RPM");
    }
}
