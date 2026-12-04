using System.Text.Json;
using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class DeviceAudioTests
{
    [Fact] public void SetUsesTheFirmwareRequestShapeThroughTheRpcPassThrough()
    {
        var command = DeviceAudio.Set(false);
        Assert.Equal("rpc", command.Cmd);
        Assert.Equal("setAudioConfig", command.Method);
        Assert.Equal("""{"params":{"enabled":false}}""", command.Params!.Value.GetRawText());
        var wire = JsonDocument.Parse(JsonSerializer.Serialize(command, Protocol.Json)).RootElement;
        Assert.Equal("setAudioConfig", wire.GetProperty("method").GetString());
        Assert.False(wire.GetProperty("params").GetProperty("params").GetProperty("enabled").GetBoolean());
        Assert.Equal("getAudioConfig", DeviceAudio.Get().Method);
        Assert.Null(DeviceAudio.Get().Params);
    }

    [Theory]
    [InlineData("""{"id":4,"result":{"enabled":true}}""", true)]
    [InlineData("""{"id":4,"result":{"enabled":false}}""", false)]
    [InlineData("""{"id":4}""", null)]
    [InlineData("""{"id":4,"result":null}""", null)]
    [InlineData("""{"id":4,"result":{"enabled":"yes"}}""", null)]
    public void ParseReadsOnlyAWellFormedFlag(string reply, bool? expected) =>
        Assert.Equal(expected, DeviceAudio.Parse(JsonDocument.Parse(reply).RootElement));

    [Fact] public void MissingReplyIsUnknown() => Assert.Null(DeviceAudio.Parse(null));
}
