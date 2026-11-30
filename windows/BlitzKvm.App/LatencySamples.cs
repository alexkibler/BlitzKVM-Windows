namespace BlitzKvm.App;

/// <summary>Bounded diagnostics; values are milliseconds, snapshots contain no target data.</summary>
internal sealed class LatencySamples
{
    private readonly object gate = new();
    private readonly double[] samples = new double[1024];
    private int count, next;
    public void Add(double milliseconds)
    {
        lock (gate)
        {
            samples[next] = Math.Max(0, milliseconds); next = (next + 1) % samples.Length;
            count = Math.Min(count + 1, samples.Length);
        }
    }
    public object Snapshot()
    {
        lock (gate)
        {
            var sorted = samples[..count]; Array.Sort(sorted);
            return new { samples = count, averageMs = count == 0 ? 0 : sorted.Average(), p95Ms = count == 0 ? 0 : sorted[(int)((count - 1) * 0.95)], maxMs = count == 0 ? 0 : sorted[^1] };
        }
    }
}
