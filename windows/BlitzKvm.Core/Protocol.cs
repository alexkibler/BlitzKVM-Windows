using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlitzKvm.Core;

public enum FrameType : byte
{
    Event = 1, AccessUnit = 2, RpcResult = 3, CommandDone = 4, Audio = 5,
    Command = 0x10, Key = 0x11, AbsolutePointer = 0x12, RelativePointer = 0x13, Wheel = 0x14
}

public sealed record IpcFrame(FrameType Type, byte[] Payload);

// Deliberately omit transport addresses, identities and raw debug strings.
public sealed record TransportStats
{
    public double RoundTripMs { get; init; }
    public double JitterMs { get; init; }
    public double BitrateKbps { get; init; }
    public int PacketsLost { get; init; }
    public ulong FramesDropped { get; init; }
    public ulong KeyframeWaits { get; init; }
}

public static class Protocol
{
    public const int MaxFrameSize = 16 << 20;
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Encode(FrameType type, ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= MaxFrameSize) throw new InvalidDataException("IPC frame too large");
        var result = new byte[payload.Length + 5];
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)payload.Length + 1);
        result[4] = (byte)type;
        payload.CopyTo(result.AsSpan(5));
        return result;
    }

    public static byte[] Command(EngineCommand command) => Encode(FrameType.Command, JsonSerializer.SerializeToUtf8Bytes(command, Json));
    public static byte[] Key(byte usage, bool down) => Encode(FrameType.Key, [usage, down ? (byte)1 : (byte)0]);
    public static byte[] AbsolutePointer(int x, int y, byte buttons)
    {
        Span<byte> p = stackalloc byte[9];
        BinaryPrimitives.WriteInt32BigEndian(p, Math.Clamp(x, 0, 32767));
        BinaryPrimitives.WriteInt32BigEndian(p[4..], Math.Clamp(y, 0, 32767));
        p[8] = (byte)(buttons & 31);
        return Encode(FrameType.AbsolutePointer, p);
    }
    public static byte[] RelativePointer(short x, short y, byte buttons)
    {
        Span<byte> p = stackalloc byte[5];
        BinaryPrimitives.WriteInt16BigEndian(p, x);
        BinaryPrimitives.WriteInt16BigEndian(p[2..], y);
        p[4] = (byte)(buttons & 31);
        return Encode(FrameType.RelativePointer, p);
    }
    public static byte[] Wheel(sbyte y, sbyte x) => Encode(FrameType.Wheel, [unchecked((byte)y), unchecked((byte)x)]);

    public static async ValueTask<IpcFrame?> ReadAsync(Stream stream, CancellationToken token = default)
    {
        var prefix = new byte[4];
        var first = await stream.ReadAsync(prefix.AsMemory(0, 1), token);
        if (first == 0) return null;
        await stream.ReadExactlyAsync(prefix.AsMemory(1), token);
        var size = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (size is 0 or > MaxFrameSize) throw new InvalidDataException("Invalid IPC frame size");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token);
        return new((FrameType)bytes[0], bytes[1..]);
    }
}

public sealed record EngineCommand(string Cmd)
{
    public long? Id { get; init; }
    public string? BaseURL { get; init; }
    public string? Password { get; init; }
    public string? DeviceID { get; init; }
    public string? CertSHA256 { get; init; }
    public bool? OfferH265 { get; init; }
    public bool? AutoQuality { get; init; }
    public string? QualityLevel { get; init; }
    public bool? ClientRefresh { get; init; }
    public bool? Audio { get; init; }
    public bool? EnableDeviceAudio { get; init; }
    public bool? NoDirectPath { get; init; }
    public bool? Paused { get; init; }
    public string? Text { get; init; }
    public int? Delay { get; init; }
    public string? Method { get; init; }
    public JsonElement? Params { get; init; }
    public string? Path { get; init; }
    public long? Target { get; init; }
    // Do not use generated record ToString: connect commands contain credentials.
    public override string ToString() => $"EngineCommand({Cmd}, id={Id})";
}

public sealed record SessionSnapshot
{
    public string Phase { get; init; } = "idle";
    public string Status { get; init; } = "Idle";
    public string? DeviceID { get; init; }
    public string? CertSHA256 { get; init; }
    public string? LastError { get; init; }
    public bool HIDReady { get; init; }
    public bool VideoReady { get; init; }
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    public double VideoFPS { get; init; }
    public string? QualityLevel { get; init; }
    public bool AutoQuality { get; init; }
    public bool PasteInProgress { get; init; }
    public string? ActiveExtension { get; init; }
    public JsonElement? SerialSettings { get; init; }
    public string? SerialConsoleError { get; init; }
}

public sealed record AccessUnit(byte Codec, bool Keyframe, uint Timestamp, long ReceivedUnixNano, byte[] AnnexB)
{
    public static AccessUnit Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length <= 14 || payload[0] is not (1 or 2)) throw new InvalidDataException("Invalid video access unit");
        return new(payload[0], (payload[1] & 1) != 0, BinaryPrimitives.ReadUInt32BigEndian(payload[2..]),
            BinaryPrimitives.ReadInt64BigEndian(payload[6..]), payload[14..].ToArray());
    }
}

public sealed record AudioPacket(byte Codec, bool Marker, ushort Sequence, uint Timestamp, long ReceivedUnixNano, byte[] Data)
{
    public static AudioPacket Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length <= 16 || payload[0] is not (1 or 2)) throw new InvalidDataException("Invalid audio packet");
        return new(payload[0], (payload[1] & 1) != 0, BinaryPrimitives.ReadUInt16BigEndian(payload[2..]),
            BinaryPrimitives.ReadUInt32BigEndian(payload[4..]), BinaryPrimitives.ReadInt64BigEndian(payload[8..]), payload[16..].ToArray());
    }
}
