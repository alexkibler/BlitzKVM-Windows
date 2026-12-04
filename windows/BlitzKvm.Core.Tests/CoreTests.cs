using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class CoreTests
{
    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], token);
    }

    [Fact] public async Task FramesSurviveEveryByteFragmentationAndUnknownTypes()
    {
        var bytes = Protocol.Encode(FrameType.Event, [1, 2, 3]).Concat(Protocol.Encode((FrameType)0xff, [])).ToArray();
        using var stream = new FragmentedStream(bytes);
        Assert.Equal(new byte[] { 0, 0, 0, 4, 1, 1, 2, 3 }, bytes[..8]);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await Protocol.ReadAsync(stream))!.Payload);
        Assert.Equal((FrameType)0xff, (await Protocol.ReadAsync(stream))!.Type);
        Assert.Null(await Protocol.ReadAsync(stream));
    }
    [Theory]
    [InlineData(0u)] [InlineData((uint)Protocol.MaxFrameSize + 1)] [InlineData(uint.MaxValue)]
    public async Task UntrustedFrameSizesAreRejectedBeforeAllocating(uint size)
    {
        var prefix = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(prefix, size);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Protocol.ReadAsync(new MemoryStream(prefix)));
    }
    [Theory] [InlineData(1)] [InlineData(3)] [InlineData(5)] [InlineData(6)]
    public async Task TruncationIsNotCleanEof(int count)
    {
        var bytes = Protocol.Encode(FrameType.Event, [1, 2, 3]);
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await Protocol.ReadAsync(new MemoryStream(bytes[..count])));
    }
    [Fact] public void BinaryReportsMatchTheEngineWireFormat()
    {
        Assert.Equal(new byte[] { 0, 0, 0, 3, 0x11, 0xe3, 1 }, Protocol.Key(0xe3, true));
        Assert.Equal(new byte[] { 0, 0, 0, 6, 0x13, 0xff, 0xfe, 0x12, 0x34, 31 }, Protocol.RelativePointer(-2, 0x1234, 255));
        Assert.Equal(new byte[] { 0, 0, 0, 3, 0x14, 0xff, 2 }, Protocol.Wheel(-1, 2));
        var pointer = Protocol.AbsolutePointer(-1, 40000, 31);
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(pointer.AsSpan(5)));
        Assert.Equal(32767, BinaryPrimitives.ReadInt32BigEndian(pointer.AsSpan(9)));
    }
    [Fact] public void ConnectUsesExactJsonNamesWithoutLeakingRecordPassword()
    {
        var command = new EngineCommand("connect") { BaseURL = "http://localhost", DeviceID = "test", CertSHA256 = "cert", Password = "test-secret", AutoQuality = false };
        using var json = JsonDocument.Parse(Protocol.Command(command).AsMemory(5));
        Assert.Equal("http://localhost", json.RootElement.GetProperty("baseURL").GetString());
        Assert.Equal("test", json.RootElement.GetProperty("deviceID").GetString());
        Assert.Equal("cert", json.RootElement.GetProperty("certSHA256").GetString());
        Assert.False(json.RootElement.GetProperty("autoQuality").GetBoolean());
        Assert.DoesNotContain("test-secret", command.ToString());
    }
    [Fact] public void VideoAndAudioHeadersHaveIndependentLayouts()
    {
        byte[] video = [2, 1, 0x12, 0x34, 0x56, 0x78, 0, 0, 0, 0, 0, 0, 1, 2, 0, 0, 1, 0x65];
        var unit = AccessUnit.Parse(video);
        Assert.True(unit.Keyframe); Assert.Equal(0x12345678u, unit.Timestamp); Assert.Equal(258, unit.ReceivedUnixNano);
        Assert.Equal(new byte[] { 0, 0, 1, 0x65 }, unit.AnnexB);
        var audio = AudioPacket.Parse([1, 1, 0x12, 0x34, 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 1, 2, 42]);
        Assert.Equal(0x1234, audio.Sequence); Assert.Equal(9u, audio.Timestamp); Assert.Equal(258, audio.ReceivedUnixNano);
        Assert.Throws<InvalidDataException>(() => AccessUnit.Parse([3, 0]));
    }
    [Theory]
    [InlineData(0x1d, false, 0xe0)] [InlineData(0x1d, true, 0xe4)]
    [InlineData(0x38, false, 0xe2)] [InlineData(0x38, true, 0xe6)]
    [InlineData(0x5b, true, 0xe3)] [InlineData(0x5c, true, 0xe7)]
    [InlineData(0x1c, false, 0x28)] [InlineData(0x1c, true, 0x58)]
    [InlineData(0x48, false, 0x60)] [InlineData(0x48, true, 0x52)]
    [InlineData(0x1e, false, 4)] [InlineData(0x56, false, 0x64)]
    [InlineData(0x36, false, 0xe5)] [InlineData(0x36, true, 0xe5)] [InlineData(0x2a, false, 0xe1)]
    [InlineData(0x45, false, 0x53)] [InlineData(0x45, true, 0x53)]
    public void ExtendedPhysicalKeysDoNotAlias(int scan, bool extended, int hid) => Assert.Equal(hid, HidKeys.FromScanCode((uint)scan, extended));
    [Theory] [InlineData(0xa2, 0xe0)] [InlineData(0xa3, 0xe4)] [InlineData(0xa4, 0xe2)] [InlineData(0xa5, 0xe6)]
    [InlineData(0xa1, 0xe5)] [InlineData(0xa0, 0xe1)]
    public void InjectedModifiersWithoutScanCodesStillRelease(int virtualKey, int hid) => Assert.Equal(hid, HidKeys.FromScanCode(0, false, (uint)virtualKey));
    [Fact] public void UnmappedScanCodeFallsBackToModifierVirtualKey() => Assert.Equal(0xe5, HidKeys.FromScanCode(0x7f, true, 0xa1));
    [Fact] public void ReleaseRequiresTheWholeChordAloneAndAllKeysUp()
    {
        var gesture = new CaptureGesture();
        Assert.False(gesture.Key(0xe0, true)); Assert.False(gesture.Key(0xe2, true));
        Assert.False(gesture.Key(0xe0, false)); Assert.True(gesture.Key(0xe2, false));
        gesture.Key(0xe0, true); gesture.Key(0xe2, true); gesture.Key(0x4c, true); gesture.Key(0x4c, false);
        Assert.False(gesture.Key(0xe0, false)); Assert.False(gesture.Key(0xe2, false));
        gesture.Key(0x04, true); gesture.Key(0xe0, true); gesture.Key(0xe2, true); gesture.Key(0x04, false);
        gesture.Key(0xe0, false); Assert.False(gesture.Key(0xe2, false));
    }
    [Fact] public void CaptureClickDoesNotInvalidateTheNextReleaseChord()
    {
        var gesture = new CaptureGesture(); gesture.Cancel();
        gesture.Key(0xe0, true); gesture.Key(0xe2, true); gesture.Key(0xe0, false);
        Assert.True(gesture.Key(0xe2, false));
        gesture.Key(0xe0, true); gesture.Key(0xe2, true); gesture.Cancel(); gesture.Key(0xe0, false);
        Assert.False(gesture.Key(0xe2, false));
    }
    [Fact] public void LetterboxingAndDragEdgesUseTheSameVideoRectangle()
    {
        var rect = VideoRect.Fit(1000, 1000, 1920, 1080);
        Assert.Equal(218.75, rect.Y); Assert.Equal(562.5, rect.Height);
        Assert.False(rect.Contains(500, 10));
        Assert.Equal((0, 0), rect.Absolute(0, rect.Y));
        Assert.Equal((32767, 32767), rect.Absolute(10000, 10000));
        Assert.Null(default(VideoRect).Absolute(0, 0));
    }
    [Theory] [InlineData("http://user:secret@host")] [InlineData("file:///tmp/device")] [InlineData("host/path")] [InlineData("https://host/?password=test")]
    public void AddressesCannotSmuggleCredentialsOrRequests(string value) => Assert.Throws<ArgumentException>(() => Device.NormalizeAddress(value));
    [Fact] public async Task DeviceStorePreservesAddressOrderAndHasNoPasswordField()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new DeviceStore(path);
            var device = new Device { Name = "Test", Addresses = ["192.168.1.40", "device.example.ts.net"] };
            await store.SaveAsync([device]);
            var loaded = Assert.Single(await store.LoadAsync());
            Assert.Equal(device.Addresses, loaded.Addresses); Assert.Equal(device.Id, loaded.Id);
            Assert.DoesNotContain("password", await File.ReadAllTextAsync(path), StringComparison.OrdinalIgnoreCase);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync([device, device]));
            Assert.Single(await store.LoadAsync());
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task InputAndSettingsCannotBypassDisconnectedOrViewOnlyGate()
    {
        await using var engine = new EngineProcess("unused", "unused.log", true);
        Assert.False(engine.SendInput(Protocol.Key(4, true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunAsync(new("paste") { Text = "test" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ConnectAsync(new("connect") { AutoQuality = true }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunAsync(new("connect") { AutoQuality = true }));
        Assert.Throws<ArgumentException>(() => engine.SendInput(Protocol.Command(new("reboot"))));
    }
    [Fact] public async Task ConcurrentWindowsCannotOverwriteOtherDeviceEntries()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var one = new DeviceStore(path); var two = new DeviceStore(path);
            var a = new Device { Name = "One", Addresses = ["http://one"] }; var b = new Device { Name = "Two", Addresses = ["http://two"] };
            await Task.WhenAll(one.UpsertAsync(a), two.UpsertAsync(b));
            await Task.WhenAll(one.UpdateAsync(a.Id, d => d with { DeviceID = "test-id" }), two.UpdateAsync(b.Id, d => d with { Name = "Renamed" }));
            var result = await one.LoadAsync(); Assert.Equal(2, result.Count);
            Assert.Equal("test-id", result.Single(d => d.Id == a.Id).DeviceID); Assert.Equal("Renamed", result.Single(d => d.Id == b.Id).Name);
        }
        finally { File.Delete(path); }
    }
    [Fact] public void RejectedPasswordCannotBeSavedForAnotherDeviceOrConnection()
    {
        var target = Guid.NewGuid(); var pending = new PendingCredential(target, "candidate-secret");
        Assert.Null(pending.ForAuthenticatedConnection(Guid.NewGuid(), "candidate-secret", "connected"));
        Assert.Null(pending.ForAuthenticatedConnection(target, "different-secret", "connected"));
        Assert.Null(pending.ForAuthenticatedConnection(target, "candidate-secret", "auth_failed"));
        Assert.Equal("candidate-secret", pending.ForAuthenticatedConnection(target, "candidate-secret", "connected"));
        Assert.DoesNotContain("candidate-secret", pending.ToString()!);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ProcessCrashFailsPendingCommandsAndReplaysConnection(bool viewOnly)
    {
        string dotnet = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        string harness = Path.Combine(AppContext.BaseDirectory, "BlitzKvm.Harness.dll");
        string log = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".log");
        await using var engine = new EngineProcess(dotnet, log, viewOnly, [harness, "--fake-engine"]);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenIdentities = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        engine.SnapshotChanged += snapshot =>
        {
            if (snapshot.Phase != "connected") return;
            seenIdentities.Enqueue(snapshot.DeviceID);
            if (engine.RestartCount == 0) first.TrySetResult(); else recovered.TrySetResult();
        };
        try
        {
            await engine.StartAsync();
            await engine.ConnectAsync(new("connect") { BaseURL = "http://localhost", Password = "fake-secret" });
            await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(!viewOnly, engine.SendInput(Protocol.Key(4, true)));
            await engine.RunAsync(new("requestKeyframe"));
            Assert.Equal(2.5, engine.TransportStats.RoundTripMs);
            Assert.Equal(1.25, engine.TransportStats.JitterMs);
            Assert.Equal(3, engine.TransportStats.PacketsLost);
            Assert.DoesNotContain("private-test-address", JsonSerializer.Serialize(engine.TransportStats));
            var inputTiming = JsonSerializer.SerializeToElement(engine.InputQueueTiming);
            Assert.Equal(viewOnly ? 0 : 1, inputTiming.GetProperty("samples").GetInt64());
            var pending = engine.RunAsync(new("ping"));
            System.Diagnostics.Process.GetProcessById(engine.ProcessId!.Value).Kill();
            await Assert.ThrowsAsync<IOException>(() => pending);
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(engine.Connected); Assert.Equal(1, engine.RestartCount);
            Assert.Equal("fake-identity", engine.Snapshot.DeviceID);
            Assert.DoesNotContain("stale-session", seenIdentities);
            await engine.RunAsync(new("disconnect"));
            await Task.Delay(50);
            Assert.False(engine.Connected); Assert.Equal("idle", engine.Snapshot.Phase);
            Assert.DoesNotContain("stale-after-disconnect", seenIdentities);
            Assert.False(engine.SendInput(Protocol.Key(4, true)));
            await engine.DisposeAsync();
            Assert.DoesNotContain("fake-secret", await File.ReadAllTextAsync(log));
        }
        finally { await engine.DisposeAsync(); File.Delete(log); }
    }
}
