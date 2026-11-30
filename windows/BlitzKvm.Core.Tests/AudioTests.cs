using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class AudioTests
{
    private static AudioPacket Packet(ushort sequence, byte codec = 1) => new(codec, true, sequence, 0, 0, [1]);
    [Fact] public void ReordersPacketsAcrossSequenceWrapWithoutTreatingEveryMarkerAsReset()
    {
        var jitter = new AudioJitterBuffer();
        jitter.Add(Packet(65535), 0); jitter.Add(Packet(1), 1); jitter.Add(Packet(0), 2);
        Assert.False(jitter.TryTake(29, out _));
        foreach (ushort seq in new ushort[] { 65535, 0, 1 })
        { Assert.True(jitter.TryTake(30, out var packet)); Assert.Equal(seq, packet!.Sequence); }
        jitter.Add(Packet(0), 31); Assert.Equal(1, jitter.Late); Assert.Equal(0, jitter.Count);
    }
    [Fact] public void WaitsForReorderingBeforeConcealingARealGap()
    {
        var jitter = new AudioJitterBuffer(0, 20);
        jitter.Add(Packet(10), 0); jitter.Add(Packet(12), 0);
        Assert.True(jitter.TryTake(0, out _)); Assert.False(jitter.TryTake(0, out _));
        Assert.False(jitter.TryTake(19, out _)); Assert.True(jitter.TryTake(20, out var lost)); Assert.Null(lost);
        Assert.True(jitter.TryTake(20, out var packet)); Assert.Equal(12, packet!.Sequence); Assert.Equal(1, jitter.Lost);
    }
    [Fact] public void LongOutageOrCodecChangeResetsTheBoundedWindow()
    {
        var jitter = new AudioJitterBuffer(0);
        jitter.Add(Packet(1), 0); int generation = jitter.Generation;
        jitter.Add(Packet(500), 1); Assert.Equal(1, jitter.Count); Assert.True(jitter.Generation > generation);
        jitter.Add(Packet(0, 2), 2000); Assert.True(jitter.TryTake(2000, out var packet)); Assert.Equal(2, packet!.Codec);
        jitter.Reset(); Assert.False(jitter.TryTake(10000, out _));
    }
    [Theory] [InlineData(255, 0)] [InlineData(127, 0)] [InlineData(0, -32124)] [InlineData(128, 32124)]
    public void MuLawReferenceValues(int encoded, int decoded) => Assert.Equal(decoded, AudioJitterBuffer.DecodeMuLaw((byte)encoded));
}
