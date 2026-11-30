using System.Diagnostics;
using System.Text.Json;
using BlitzKvm.Core;

namespace BlitzKvm.App;

internal sealed class VideoPanel : Panel
{
    public Action<int>? HorizontalWheel;
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x20e) { HorizontalWheel?.Invoke(unchecked((short)((long)message.WParam >> 16))); return; }
        base.WndProc(ref message);
    }
}

internal sealed class MainForm : Form
{
    private readonly string[] args;
    private readonly VideoPanel video = new() { Dock = DockStyle.Fill, BackColor = Color.Black, TabStop = true };
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripComboBox selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 8 };
    private readonly DeviceStore store = new(DeviceStore.DefaultPath);
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private List<Device> devices = [];
    private Device? device;
    private bool persistDevice, connecting, closing, cursorHidden, fullRange;
    private string? password, pendingPassword;
    private EngineProcess? engine;
    private KeyboardCapture? keyboard;
    private VideoDecoder? decoder;
    private AudioPlayer? audio;
    private bool audioEnabled, enableDeviceAudio;
    private VideoRenderer? renderer;
    private byte buttons;
    private int wheelX, wheelY, attempts;
    private long displayed, lastDisplayCount;
    private int receivedUnits;
    private int lastVideoWidth, lastVideoHeight, resolutionChanges;
    private double fps, latency, lastFpsTime;
    private string phase = "idle", codec = "—", error = "";
    private string? reportPath;
    private int diagnosticSeconds;
    private readonly ToolStripMenuItem sessionMenu = new("Session");
    private readonly ToolStripMenuItem qualityMenu = new("Quality");
    private readonly ToolStripMenuItem audioMenu = new("Receive audio") { CheckOnClick = true };
    private readonly ToolStripMenuItem enableAudioMenu = new("Turn on device audio…");
    private readonly List<Form> toolWindows = [];
    public event Action? NewWindowRequested;
    private bool ViewOnly => args.Contains("--view-only");
    private string? Value(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();

    public MainForm(string[] args)
    {
        this.args = args;
        Text = "BlitzKVM Windows"; ClientSize = new(1152, 760); MinimumSize = new(640, 400);
        var menu = new MenuStrip();
        var devicesMenu = new ToolStripMenuItem("Devices");
        devicesMenu.DropDownItems.Add("Add device…", null, async (_, _) => await EditDevice(false));
        devicesMenu.DropDownItems.Add("Edit selected…", null, async (_, _) => await EditDevice(true));
        devicesMenu.DropDownItems.Add("Connect", null, async (_, _) => await ConnectSelected());
        devicesMenu.DropDownItems.Add("New session window", null, (_, _) => { ReleaseCapture(); NewWindowRequested?.Invoke(); });
        devicesMenu.DropDownItems.Add("Disconnect", null, async (_, _) => { ReleaseCapture(); if (engine is not null) await Action(new("disconnect")); });
        sessionMenu.DropDownItems.Add("Send Ctrl+Alt+Del", null, async (_, _) => await SendCad());
        sessionMenu.DropDownItems.Add("Paste as keystrokes…", null, async (_, _) =>
        {
            ReleaseCapture(); var text = Dialogs.Text(this, "Paste as keystrokes", "Text to type on the remote computer");
            if (text is not null) { var result = await Action(new("paste") { Text = text }); if (result is { } r && r.TryGetProperty("invalid", out var invalid)) MessageBox.Show(this, "Characters not typed: " + invalid.GetString(), "Paste"); }
        });
        sessionMenu.DropDownItems.Add("Request keyframe", null, async (_, _) => await Action(new("requestKeyframe")));
        sessionMenu.DropDownItems.Add("Reconnect", null, async (_, _) => { if (device is not null) await ConnectDevice(device, password, persistDevice); });
        qualityMenu.DropDownItems.Add("Auto", null, async (_, _) => await SetQuality(null));
        foreach (string level in new[] { "minimal", "low", "balanced", "high", "maximum" })
            qualityMenu.DropDownItems.Add(level, null, async (_, _) => await SetQuality(level));
        sessionMenu.DropDownItems.Add(qualityMenu);
        audioMenu.Click += async (_, _) =>
        {
            ReleaseCapture(); audioEnabled = audioMenu.Checked; audio?.SetEnabled(audioEnabled);
            await Action(new("setAudio") { Audio = audioEnabled });
        };
        enableAudioMenu.Click += async (_, _) =>
        {
            ReleaseCapture();
            if (ViewOnly || device is null) return;
            if (MessageBox.Show(this, "Turn on the JetKVM's audio setting and reconnect? This changes its saved audio configuration.", "Enable device audio", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            enableDeviceAudio = audioEnabled = audioMenu.Checked = true; audio?.SetEnabled(true);
            await ConnectDevice(device, password, persistDevice);
        };
        sessionMenu.DropDownItems.Add(audioMenu); sessionMenu.DropDownItems.Add(enableAudioMenu);
        sessionMenu.DropDownItems.Add("Virtual media…", null, (_, _) => ShowTool(e => new MediaForm(e)));
        sessionMenu.DropDownItems.Add("Serial console…", null, (_, _) => ShowTool(e => new SerialForm(e)));
        sessionMenu.DropDownItems.Add("Release capture", null, (_, _) => ReleaseCapture());
        menu.Items.AddRange([devicesMenu, sessionMenu, new ToolStripLabel("Device:"), selector]);
        selector.SelectedIndexChanged += (_, _) => { if (!connecting) ReleaseCapture(); };
        menu.MenuActivate += (_, _) => ReleaseCapture();
        var strip = new StatusStrip(); strip.Items.Add(status);
        Controls.Add(video); Controls.Add(strip); Controls.Add(menu); MainMenuStrip = menu;
        video.Resize += (_, _) => { if (!closing && renderer is not null && video.Width > 0 && video.Height > 0) { try { renderer.Resize(video.Width, video.Height); } catch (Exception ex) { error = ex.Message; } } };
        video.MouseDown += (_, e) => Pointer(e, true, false);
        video.MouseUp += (_, e) => Pointer(e, false, true);
        video.MouseMove += (_, e) => Pointer(e, false, false);
        video.MouseLeave += (_, _) => RestoreCursor();
        video.MouseCaptureChanged += (_, _) => { if (!video.Capture && buttons != 0) ReleaseCapture(); };
        video.MouseWheel += (_, e) => Wheel(e.Delta, false);
        video.HorizontalWheel = delta => Wheel(delta, true);
        Deactivate += (_, _) => ReleaseCapture();
        timer.Tick += (_, _) => TickVideo();
        Shown += async (_, _) => await Initialize();
        FormClosing += OnClosing;
    }
    private void Post(Action action)
    {
        if (closing || !IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => { if (!closing) action(); }); } catch (InvalidOperationException) { }
    }
    private async Task Initialize()
    {
        try
        {
            reportPath = Value("--report"); int.TryParse(Value("--seconds"), out diagnosticSeconds);
            renderer = new(video.Handle, video.Width, video.Height);
            int.TryParse(Value("--decode-delay-ms"), out int decodeDelay);
            decoder = new(Value("--ffmpeg") ?? Environment.GetEnvironmentVariable("BLITZKVM_FFMPEG") ?? AppContext.BaseDirectory, !args.Contains("--software"), decodeDelay);
            decoder.KeyframeNeeded += () => { if (engine?.Connected == true) _ = Action(new("requestKeyframe")); };
            decoder.Diagnostic += message => Post(() => error = message);
            audio = new(args.Contains("--audio-muted"));
            audioEnabled = audioMenu.Checked = args.Contains("--audio"); audio.SetEnabled(audioEnabled);
            audio.Diagnostic += message => Post(() => error = message);
            try { devices = await store.LoadAsync(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not load devices"); }
            RefreshSelector(); timer.Start();
            if (Value("--address") is { } address)
            {
                await ConnectDevice(new Device { Name = "JetKVM", Addresses = [Device.NormalizeAddress(address)] }, Environment.GetEnvironmentVariable("BLITZKVM_PASSWORD"), false);
            }
            else if (devices.Count > 0) status.Text = "Select a device and choose Devices → Connect";
            else status.Text = "Choose Devices → Add device to begin";
        }
        catch (Exception ex) { error = "Startup: " + ex.Message; status.Text = error; if (diagnosticSeconds > 0) Close(); }
    }
    private void RefreshSelector()
    {
        selector.Items.Clear(); foreach (var d in devices) selector.Items.Add(d.Name);
        if (selector.Items.Count > 0) selector.SelectedIndex = 0;
    }
    private async Task EditDevice(bool existing)
    {
        ReleaseCapture();
        Device? old = existing && selector.SelectedIndex >= 0 ? devices[selector.SelectedIndex] : null;
        var edited = Dialogs.EditDevice(this, old);
        if (edited is null) return;
        if (old is null) devices.Add(edited); else devices[devices.IndexOf(old)] = edited;
        try { await store.SaveAsync(devices); RefreshSelector(); selector.SelectedIndex = devices.FindIndex(d => d.Id == edited.Id); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save devices"); }
    }
    private async Task ConnectSelected()
    {
        if (selector.SelectedIndex < 0) return;
        var selected = devices[selector.SelectedIndex];
        string? saved;
        try { saved = Credentials.Read(selected.Id); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Credential Manager"); return; }
        await ConnectDevice(selected, saved, true);
    }
    private async Task ConnectDevice(Device selected, string? secret, bool persist)
    {
        if (connecting || closing) return;
        connecting = true; ReleaseCapture(); decoder?.Reset(); error = "";
        try
        {
            keyboard?.Dispose(); keyboard = null;
            foreach (var window in toolWindows.ToArray()) window.Close();
            if (engine is not null) { var previous = engine; engine = null; await previous.DisposeAsync(); }
            device = selected; password = secret; persistDevice = persist;
            var current = new EngineProcess(Value("--engine") ?? Environment.GetEnvironmentVariable("BLITZKVM_ENGINE") ?? Path.Combine(AppContext.BaseDirectory, "blitzkvm-engine.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzKvm", "logs", $"engine-{selected.Id:N}.log"), ViewOnly);
            engine = current;
            keyboard = new(current, () => { buttons = 0; video.Capture = false; RestoreCursor(); });
            current.VideoReceived += unit =>
            {
                if (!ReferenceEquals(engine, current)) return;
                if (args.Contains("--inject-decode-error") && Interlocked.Increment(ref receivedUnits) == 60)
                    decoder?.Submit(unit with { Keyframe = true, AnnexB = [0, 0, 0, 1, 0xff, 0xff, 0xff] });
                else decoder?.Submit(unit);
            };
            current.SnapshotChanged += snap => Post(() => { if (ReferenceEquals(engine, current)) OnSnapshot(snap); });
            current.Restarted += () => Post(() => { ReleaseCapture(); decoder?.Reset(); });
            current.AudioReceived += packet => { if (ReferenceEquals(engine, current)) audio?.Receive(packet); };
            current.Diagnostic += text => Post(() => error = text);
            await current.StartAsync();
            foreach (string address in selected.Addresses)
            {
                attempts++;
                var reached = new TaskCompletionSource<SessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(SessionSnapshot s) { if (s.Phase is "connected" or "auth_failed" or "fatal_error" or "other_session") reached.TrySetResult(s); }
                current.SnapshotChanged += Observe;
                try
                {
                    await current.ConnectAsync(new("connect")
                    {
                        BaseURL = Device.NormalizeAddress(address), Password = secret, DeviceID = selected.DeviceID, CertSHA256 = selected.CertSHA256,
                        OfferH265 = !args.Contains("--h264"), AutoQuality = !ViewOnly && !args.Contains("--no-quality") && selected.AutoQuality,
                        QualityLevel = ViewOnly || selected.AutoQuality ? null : selected.QualityLevel,
                        ClientRefresh = false, Audio = audioEnabled, EnableDeviceAudio = !ViewOnly && enableDeviceAudio
                    });
                    var snapshot = await reached.Task.WaitAsync(TimeSpan.FromSeconds(18));
                    if (snapshot.Phase == "connected") return;
                    // Stop address fallback on authentication/identity/trust failures.
                    return;
                }
                catch (TimeoutException) { error = "Address timed out; trying next configured address"; }
                finally { current.SnapshotChanged -= Observe; }
            }
            await current.RunAsync(new("disconnect")); error = "None of the configured addresses connected";
        }
        catch (Exception ex) { error = "Connection: " + ex.Message; }
        finally { connecting = false; }
    }
    private async void OnSnapshot(SessionSnapshot snapshot)
    {
        bool changed = phase != snapshot.Phase; phase = snapshot.Phase;
        if (phase != "connected") { ReleaseCapture(); if (changed) audio?.Reset(); }
        if (phase == "connected" && device is not null)
        {
            device = device with { DeviceID = snapshot.DeviceID ?? device.DeviceID, CertSHA256 = snapshot.CertSHA256 ?? device.CertSHA256 };
            try
            {
                if (persistDevice)
                {
                    if (pendingPassword is not null) { Credentials.Write(device.Id, pendingPassword); pendingPassword = null; }
                    int index = devices.FindIndex(d => d.Id == device.Id);
                    if (index >= 0 && devices[index] != device) { devices[index] = device; await store.SaveAsync(devices); }
                }
            }
            catch (Exception ex) { error = "Could not save trusted device: " + ex.Message; }
        }
        if (!changed || diagnosticSeconds > 0 || device is null) return;
        if (phase == "auth_failed" && !snapshot.Status.Contains("locked", StringComparison.OrdinalIgnoreCase))
        {
            var text = Dialogs.Text(this, "Device password", "Enter the JetKVM access password", true);
            if (text is not null) { password = text; pendingPassword = text; await WaitAndReconnect(); }
        }
        else if (phase == "fatal_error")
        {
            if (snapshot.Status.Contains("certificate changed", StringComparison.OrdinalIgnoreCase))
            {
                if (MessageBox.Show(this, "The device certificate changed. No password was sent. Trust the replacement certificate only if you expected this change.\n\nTrust the new certificate?", "Certificate changed", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                { device = device with { CertSHA256 = null }; await WaitAndReconnect(); }
            }
            else MessageBox.Show(this, snapshot.Status, "Connection stopped", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
    private async Task WaitAndReconnect()
    {
        while (connecting && !closing) await Task.Delay(50);
        if (device is not null && !closing) await ConnectDevice(device, password, persistDevice);
    }
    private async Task<JsonElement?> Action(EngineCommand command)
    {
        try { return engine is null ? null : await engine.RunAsync(command); }
        catch (Exception ex) { Post(() => error = ex.Message); return null; }
    }
    private async Task SetQuality(string? level)
    {
        if (ViewOnly || device is null || engine?.Connected != true) return;
        ReleaseCapture();
        await Action(level is null ? new("setAutoQuality") { AutoQuality = true } : new("setQualityLevel") { QualityLevel = level });
        device = device with { AutoQuality = level is null, QualityLevel = level };
        if (persistDevice) { int i = devices.FindIndex(d => d.Id == device.Id); if (i >= 0) devices[i] = device; try { await store.SaveAsync(devices); } catch (Exception ex) { error = ex.Message; } }
    }
    private async Task SendCad()
    {
        ReleaseCapture(); if (engine?.Connected != true || ViewOnly) return;
        foreach (byte key in new byte[] { 0xe0, 0xe2, 0x4c }) engine.SendInput(Protocol.Key(key, true));
        await Task.Delay(120);
        foreach (byte key in new byte[] { 0x4c, 0xe2, 0xe0 }) engine.SendInput(Protocol.Key(key, false));
        await Task.Delay(30); await engine.ReleaseAllAsync();
    }
    private void ReleaseCapture()
    {
        keyboard?.Release(); buttons = 0; video.Capture = false; wheelX = wheelY = 0; RestoreCursor();
    }
    private void ShowTool(Func<EngineProcess, Form> create)
    {
        ReleaseCapture(); if (engine?.Connected != true || ViewOnly) return;
        var window = create(engine); toolWindows.Add(window);
        window.FormClosed += (_, _) => toolWindows.Remove(window);
        window.Show(this);
    }
    private void RestoreCursor() { if (cursorHidden) { Cursor.Show(); cursorHidden = false; } }
    private void Pointer(MouseEventArgs e, bool down, bool up)
    {
        if (engine?.Connected != true || ViewOnly || renderer is null) return;
        var rect = renderer.Layout;
        if (down && rect.Contains(e.X, e.Y))
        {
            try { video.Focus(); keyboard?.Capture(device?.ReleaseGesture ?? ReleaseGesture.ControlAlt); }
            catch (Exception ex) { error = ex.Message; ReleaseCapture(); return; }
        }
        if (keyboard?.Captured != true) return;
        if (rect.Contains(e.X, e.Y) && !cursorHidden) { Cursor.Hide(); cursorHidden = true; }
        if (!rect.Contains(e.X, e.Y)) RestoreCursor();
        byte bit = e.Button switch { MouseButtons.Left => 1, MouseButtons.Right => 2, MouseButtons.Middle => 4, MouseButtons.XButton1 => 8, MouseButtons.XButton2 => 16, _ => 0 };
        if (down) { buttons |= bit; video.Capture = true; keyboard.CancelGesture(); }
        if (up) buttons &= (byte)~bit;
        if (rect.Absolute(e.X, e.Y) is { } p) engine.SendInput(Protocol.AbsolutePointer(p.X, p.Y, buttons));
        if (up && buttons == 0) video.Capture = false;
    }
    private void Wheel(int delta, bool horizontal)
    {
        if (keyboard?.Captured != true || engine?.Connected != true) return;
        keyboard.CancelGesture();
        if (horizontal) wheelX += delta; else wheelY += delta;
        int x = Math.Clamp(wheelX / 120, -127, 127), y = Math.Clamp(wheelY / 120, -127, 127);
        wheelX -= x * 120; wheelY -= y * 120;
        if (x != 0 || y != 0) engine.SendInput(Protocol.Wheel((sbyte)y, (sbyte)x));
    }
    private void TickVideo()
    {
        if (decoder?.TakeLatest() is { } frame && renderer is not null && WindowState != FormWindowState.Minimized)
        {
            try
            {
                renderer.Draw(frame); displayed++; codec = frame.Unit.Codec == 2 ? "H.265" : "H.264"; fullRange = frame.FullRange;
                if (lastVideoWidth != 0 && (lastVideoWidth != frame.Width || lastVideoHeight != frame.Height)) resolutionChanges++;
                lastVideoWidth = frame.Width; lastVideoHeight = frame.Height;
                latency = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L - frame.Unit.ReceivedUnixNano) / 1e6);
            }
            catch (Exception ex) { error = "Render: " + ex.Message; }
        }
        double now = watch.Elapsed.TotalSeconds;
        if (now - lastFpsTime >= 1) { fps = (displayed - lastDisplayCount) / (now - lastFpsTime); lastDisplayCount = displayed; lastFpsTime = now; }
        sessionMenu.Enabled = engine?.Connected == true; qualityMenu.Enabled = !ViewOnly;
        enableAudioMenu.Enabled = !ViewOnly;
        status.Text = $"{phase}  |  {codec} {decoder?.Mode}  |  {fps:F1} fps  |  receipt→present {latency:F1} ms  |  {(ViewOnly ? "View only" : keyboard?.Captured == true ? "Captured · release " + device?.ReleaseGesture : "Click video to capture")}  {error}";
        if (diagnosticSeconds > 0 && watch.Elapsed.TotalSeconds >= diagnosticSeconds) Close();
    }
    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closing) return;
        e.Cancel = true; closing = true; timer.Stop(); ReleaseCapture(); keyboard?.Dispose();
        foreach (var window in toolWindows.ToArray()) window.Close();
        if (engine is not null) await engine.DisposeAsync();
        var report = new { connected = phase == "connected", displayed, decoded = decoder?.Decoded, dropped = decoder?.Dropped, decodeErrors = decoder?.Errors, mode = decoder?.Mode, codec, fullRange, videoWidth = lastVideoWidth, videoHeight = lastVideoHeight, resolutionChanges, receiptToPresentMs = latency, attempts, audioPackets = audio?.DecodedPackets, audioSamples = audio?.Samples, audioErrors = audio?.Errors, audioCodec = audio?.Codec, audioPeak = audio?.Peak, error };
        decoder?.Dispose(); audio?.Dispose(); renderer?.Dispose(); timer.Dispose();
        if (reportPath is not null) { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!); await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report)); }
        Close();
    }
}
