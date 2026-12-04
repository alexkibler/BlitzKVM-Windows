using System.Text.Json;

namespace BlitzKvm.Core;

/// <summary>
/// The JetKVM's own audio setting, read and changed through the engine's
/// pass-through "rpc" command (firmware getAudioConfig / setAudioConfig), so the
/// pinned engine stays unmodified. The firmware keeps audio off without an error
/// while its USB audio function is off, so callers re-read after setting. Turning
/// audio on only reaches a session that connects afterwards.
/// </summary>
public static class DeviceAudio
{
    public static EngineCommand Get() => new("rpc") { Method = "getAudioConfig" };

    public static EngineCommand Set(bool enabled) => new("rpc")
    {
        Method = "setAudioConfig",
        Params = JsonSerializer.SerializeToElement(new { @params = new { enabled } }),
    };

    /// <summary>Reads the enabled flag from an rpc result frame; null if absent or malformed.</summary>
    public static bool? Parse(JsonElement? reply) =>
        reply is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
        && result.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? enabled.GetBoolean() : null;
}
