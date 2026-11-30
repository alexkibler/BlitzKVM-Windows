using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class PointerTests
{
    [Fact] public void HighRateMovesKeepOnlyNewestAndNeverLoseDragTransitions()
    {
        var reports = new List<(int, int, byte)>();
        var motion = new PointerMotion((x, y, buttons) => reports.Add((x, y, buttons)));
        for (int i = 0; i < 10000; i++) motion.Move(i, i, 0);
        Assert.Empty(reports);
        motion.Transition(10000, 10000, 1);
        motion.Move(20000, 20000, 1); motion.Move(30000, 30000, 1);
        motion.Transition(32767, 32767, 0);
        motion.Flush();
        Assert.Equal(new (int, int, byte)[] { (9999, 9999, 0), (10000, 10000, 1), (30000, 30000, 1), (32767, 32767, 0) }, reports);
        Assert.Equal(10000, motion.Coalesced);
    }
    [Fact] public void ReleaseDiscardsPendingMovementBeforeAnotherSession()
    {
        var reports = new List<(int, int, byte)>();
        var motion = new PointerMotion((x, y, buttons) => reports.Add((x, y, buttons)));
        motion.Move(100, 100, 1); motion.Reset(); motion.Flush();
        Assert.Empty(reports);
        motion.Move(200, 200, 0); motion.Flush();
        Assert.Equal(new (int, int, byte)[] { (200, 200, 0) }, reports);
    }
}
