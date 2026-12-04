using System.Runtime.CompilerServices;
using System.Text;
using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class ScrollTests
{
    [Fact] public void DefaultSendsOneStepPerNotchAndKeepsWindowsDirection()
    {
        var scroll = new ScrollAccumulator();
        Assert.Equal(((sbyte)0, (sbyte)1), scroll.Add(120, false));
        Assert.Equal(((sbyte)0, (sbyte)-1), scroll.Add(-120, false));
        Assert.Equal(((sbyte)1, (sbyte)0), scroll.Add(120, true));
    }

    [Fact] public void InvertFlipsBothAxes()
    {
        var scroll = new ScrollAccumulator { Invert = true };
        Assert.Equal(((sbyte)0, (sbyte)-1), scroll.Add(120, false));
        Assert.Equal(((sbyte)-1, (sbyte)0), scroll.Add(120, true));
    }

    [Fact] public void SensitivityScalesStepsAndCarriesFractions()
    {
        var fast = new ScrollAccumulator { Sensitivity = 3 };
        Assert.Equal((sbyte)3, fast.Add(120, false).Y);
        var slow = new ScrollAccumulator { Sensitivity = 0.5 };
        Assert.Equal((sbyte)0, slow.Add(120, false).Y);
        Assert.Equal((sbyte)1, slow.Add(120, false).Y);
    }

    [Fact] public void TrackpadDeltasAccumulateAndReversalIsImmediate()
    {
        var scroll = new ScrollAccumulator();
        int sent = 0;
        for (int i = 0; i < 12; i++) sent += scroll.Add(30, false).Y; // 3 notches in quarter steps
        Assert.Equal(3, sent);
        scroll.Add(90, false); // 0.75 pending downward
        Assert.Equal((sbyte)-1, scroll.Add(-120, false).Y); // pending remainder does not swallow reversal
    }

    [Fact] public void ExtremeValuesStayInHidRangeAndSensitivityIsClamped()
    {
        var scroll = new ScrollAccumulator { Sensitivity = 1000 };
        Assert.Equal(ScrollAccumulator.Sensitivities[^1], scroll.Sensitivity);
        Assert.Equal((sbyte)127, scroll.Add(short.MaxValue * 120, false).Y);
        scroll.Sensitivity = double.NaN;
        Assert.Equal(1, scroll.Sensitivity);
        scroll.Reset();
        Assert.Equal((sbyte)0, scroll.Add(0, true).X);
    }

    [Fact] public async Task ScrollPreferencesRoundTripAndOldFilesDefault()
    {
        string path = Path.Combine(Path.GetTempPath(), "blitzkvm-scroll-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new DeviceStore(path);
            var device = new Device { Name = "Test", Addresses = ["http://192.0.2.10"], InvertScroll = true, ScrollSensitivity = 2 };
            await store.UpsertAsync(device);
            var loaded = Assert.Single(await store.LoadAsync());
            Assert.True(loaded.InvertScroll); Assert.Equal(2, loaded.ScrollSensitivity);
            // A file written before these settings existed: same shape, without the two properties.
            var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsArray();
            foreach (var entry in json)
                foreach (var key in entry!.AsObject().Select(p => p.Key).Where(k => k.Contains("Scroll", StringComparison.OrdinalIgnoreCase)).ToList())
                    entry.AsObject().Remove(key);
            Assert.DoesNotContain("scroll", json.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            await File.WriteAllTextAsync(path, json.ToJsonString());
            var old = Assert.Single(await store.LoadAsync());
            Assert.False(old.InvertScroll); Assert.Equal(1, old.ScrollSensitivity);
        }
        finally { File.Delete(path); }
    }

    // Roslyn reads a BOM-less file that is not valid UTF-8 as the system code page, which
    // garbles every non-ASCII string in it (e.g. "…" shown as "â€¦" in menus).
    [Fact] public void WindowsSourcesAreValidUtf8()
    {
        string windows = Path.GetFullPath(Path.Combine(SourceDirectory(), ".."));
        var strict = new UTF8Encoding(false, true);
        var files = Directory.EnumerateFiles(windows, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            try { strict.GetString(File.ReadAllBytes(file)); }
            catch (DecoderFallbackException) { Assert.Fail($"{Path.GetRelativePath(windows, file)} is not valid UTF-8"); }
        }
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
