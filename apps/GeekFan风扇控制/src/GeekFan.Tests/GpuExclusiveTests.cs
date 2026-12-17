using GeekFan.Core.Gpu;

namespace GeekFan.Tests;

public sealed class GpuExclusiveTests
{
    private const string Edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
    private const string Steam = @"C:\Program Files (x86)\Steam\bin\cef\cef.win64\steamwebhelper.exe";
    private const string Claude = "Claude_pzs8sxrjxfjjc!Claude";

    private sealed class FakePreferences : IGpuPreferenceStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Writes { get; private set; }

        public string? Get(string exePath) => Values.TryGetValue(exePath, out var v) ? v : null;

        public void Set(string exePath, string? data)
        {
            Writes++;
            if (data is null)
                Values.Remove(exePath);
            else
                Values[exePath] = data;
        }
    }

    private sealed class MemoryStateStore : IGpuExclusiveStateStore
    {
        public GpuExclusiveState Saved { get; private set; } = new();
        public GpuExclusiveState Load() => Saved;
        public void Save(GpuExclusiveState state) => Saved = state;
    }

    [Theory]
    [InlineData(null, 1, "GpuPreference=1;")]
    [InlineData("", 1, "GpuPreference=1;")]
    [InlineData("GpuPreference=2;", 1, "GpuPreference=1;")]
    [InlineData("SwapEffectUpgradeEnable=1;", 1, "GpuPreference=1;SwapEffectUpgradeEnable=1;")]
    [InlineData("GpuPreference=1;SwapEffectUpgradeEnable=1;", null, "SwapEffectUpgradeEnable=1;")]
    [InlineData("GpuPreference=1;", null, null)]
    [InlineData("VRROptimizeEnable=0;GpuPreference=2;", 1, "GpuPreference=1;VRROptimizeEnable=0;")]
    public void SetsOnlyTheGpuToken(string? data, int? preference, string? expected) =>
        Assert.Equal(expected, GpuExclusive.WithGpuPreference(data, preference));

    [Fact]
    public void ApplyThenRestoreAllPutsEverythingBack()
    {
        var prefs = new FakePreferences();
        prefs.Values[Steam] = "GpuPreference=2;SwapEffectUpgradeEnable=1;";
        var router = new GpuExclusive(prefs, new MemoryStateStore());
        router.SetEnabled(true, "boot-1");

        router.Apply(Edge, "msedge", GpuExclusive.Integrated, "boot-1");
        router.Apply(Steam, "steamwebhelper", GpuExclusive.Integrated, "boot-1");
        router.Apply(Claude, "claude", GpuExclusive.Integrated, "boot-1");
        Assert.Equal("GpuPreference=1;", prefs.Values[Edge]);
        Assert.Equal("GpuPreference=1;SwapEffectUpgradeEnable=1;", prefs.Values[Steam]);
        Assert.Equal("GpuPreference=1;", prefs.Values[Claude]);
        Assert.Equal(GpuExclusive.Integrated, router.TargetOf("MSEDGE"));
        Assert.Null(router.TargetOf("Weixin"));

        Assert.Equal(["msedge", "steamwebhelper", "claude"], router.RestoreAll());
        Assert.False(prefs.Values.ContainsKey(Edge));
        Assert.False(prefs.Values.ContainsKey(Claude));
        Assert.Equal("GpuPreference=2;SwapEffectUpgradeEnable=1;", prefs.Values[Steam]);
        Assert.False(router.State.Enabled);
        Assert.Empty(router.State.Entries);
    }

    [Fact]
    public void MovingBackAndForthKeepsTheFirstOriginal()
    {
        var prefs = new FakePreferences();
        prefs.Values[Edge] = "GpuPreference=1;";
        var router = new GpuExclusive(prefs, new MemoryStateStore());
        router.Apply(Edge, "msedge", GpuExclusive.Discrete, "boot-1");
        router.Apply(Edge, "msedge", GpuExclusive.Integrated, "boot-1");
        router.Apply(Edge, "msedge", GpuExclusive.Discrete, "boot-1");
        Assert.Equal("GpuPreference=2;", prefs.Values[Edge]);
        Assert.Single(router.State.Entries);

        router.RestoreAll();
        Assert.Equal("GpuPreference=1;", prefs.Values[Edge]);
    }

    [Fact]
    public void RestoreKeepsTokensWindowsAddedMeanwhile()
    {
        var prefs = new FakePreferences();
        var router = new GpuExclusive(prefs, new MemoryStateStore());
        router.Apply(Edge, "msedge", GpuExclusive.Integrated, "boot-1");
        prefs.Values[Edge] = "GpuPreference=1;AutoHDREnable=1;";

        router.RestoreAll();
        Assert.Equal("AutoHDREnable=1;", prefs.Values[Edge]);
    }

    [Fact]
    public void ARestartUndoesEverythingFromTheLastBootOnly()
    {
        var prefs = new FakePreferences();
        var store = new MemoryStateStore();
        var first = new GpuExclusive(prefs, store);
        first.SetEnabled(true, "boot-1");
        first.Apply(Edge, "msedge", GpuExclusive.Integrated, "boot-1");

        // Same boot (GeekFan itself restarted): nothing changes.
        var sameBoot = new GpuExclusive(prefs, store);
        Assert.False(sameBoot.ResetIfRebooted("boot-1"));
        Assert.True(sameBoot.State.Enabled);
        Assert.Equal("GpuPreference=1;", prefs.Values[Edge]);

        // New boot: back to defaults and switched off.
        var nextBoot = new GpuExclusive(prefs, store);
        Assert.True(nextBoot.ResetIfRebooted("boot-2"));
        Assert.False(prefs.Values.ContainsKey(Edge));
        Assert.False(nextBoot.State.Enabled);
        Assert.Equal("boot-2", nextBoot.State.BootId);
        Assert.False(nextBoot.ResetIfRebooted("boot-3"));
    }

    [Fact]
    public void RestoreWithNothingTouchedWritesNothing()
    {
        var prefs = new FakePreferences();
        var router = new GpuExclusive(prefs, new MemoryStateStore());
        router.SetEnabled(true, "boot-1");
        Assert.Empty(router.RestoreAll());
        Assert.Equal(0, prefs.Writes);
    }

    [Fact]
    public void JsonStoreRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"geekfan-gpu-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonGpuExclusiveStateStore(path);
            Assert.False(store.Load().Enabled);
            store.Save(new GpuExclusiveState
            {
                Enabled = true,
                BootId = "boot-1",
                Entries =
                [
                    new GpuExclusiveEntry { ExePath = Edge, ProcessName = "msedge", Previous = null, Preference = 1 },
                    new GpuExclusiveEntry { ExePath = Steam, ProcessName = "steamwebhelper", Previous = "GpuPreference=2;", Preference = 1 }
                ]
            });
            var loaded = store.Load();
            Assert.True(loaded.Enabled);
            Assert.Equal("boot-1", loaded.BootId);
            Assert.Null(loaded.Entries[0].Previous);
            Assert.Equal("GpuPreference=2;", loaded.Entries[1].Previous);
            Assert.Equal(1, loaded.Entries[1].Preference);

            File.WriteAllText(path, "{ not json");
            Assert.False(store.Load().Enabled);
            Assert.True(File.Exists(path + ".bad"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bad");
        }
    }
}
