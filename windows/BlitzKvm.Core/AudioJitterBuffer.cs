namespace BlitzKvm.Core;

/// <summary>Small RTP reorder window. A successful take with null packet denotes one lost packet.</summary>
public sealed class AudioJitterBuffer(int startupMs = 30, int reorderMs = 20)
{
    private readonly object gate = new();
    private readonly Dictionary<ushort, AudioPacket> packets = [];
    private ushort? expected;
    private long playableAt, gapAt = -1, lastArrival;
    private byte codec;
    public long Late { get; private set; }
    public long Lost { get; private set; }
    public int Generation { get; private set; }
    public int Count { get { lock (gate) return packets.Count; } }
    public void Reset()
    {
        lock (gate) { packets.Clear(); expected = null; gapAt = -1; Generation++; }
    }
    public void Add(AudioPacket packet, long nowMs)
    {
        lock (gate)
        {
            // Stock PCMU marks every packet; marker alone cannot identify a new stream.
            if (expected is null || codec != packet.Codec || nowMs - lastArrival > 1000 || unchecked((short)(packet.Sequence - expected.Value)) > 64)
            {
                packets.Clear(); expected = packet.Sequence; playableAt = nowMs + startupMs; codec = packet.Codec; gapAt = -1; Generation++;
            }
            lastArrival = nowMs;
            if (unchecked((short)(packet.Sequence - expected.Value)) < 0) { Late++; return; }
            packets.TryAdd(packet.Sequence, packet);
        }
    }
    public bool TryTake(long nowMs, out AudioPacket? packet)
    {
        lock (gate)
        {
            packet = null;
            if (expected is null || nowMs < playableAt || packets.Count == 0) return false;
            if (packets.Remove(expected.Value, out packet))
            { expected = unchecked((ushort)(expected.Value + 1)); gapAt = -1; return true; }
            if (gapAt < 0) gapAt = nowMs + reorderMs;
            if (nowMs < gapAt) return false;
            Lost++; expected = unchecked((ushort)(expected.Value + 1)); gapAt = -1;
            return true;
        }
    }
    public static short DecodeMuLaw(byte value)
    {
        int code = (~value) & 255;
        int magnitude = (((code & 15) << 3) + 0x84) << ((code >> 4) & 7);
        return (short)((code & 0x80) != 0 ? 0x84 - magnitude : magnitude - 0x84);
    }
}
