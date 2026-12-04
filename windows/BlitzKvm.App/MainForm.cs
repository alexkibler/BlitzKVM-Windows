using System.Diagnostics;
using System.Text.Json;
using BlitzKvm.Core;
using System.Net.NetworkInformation;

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
    private readonly DebugLog debugLog = new();
    private System.Threading.Timer? debugHeartbeat;
    private long lastUiTick = Stopwatch.GetTimestamp();
    private readonly ToolStripMenuItem loggingMenu = new("Verbose logging") { CheckOnClick = true };
    private readonly Guid windowId = Guid.NewGuid();
    private readonly VideoPanel video = new() { Dock = DockStyle.Fill, BackColor = Color.Black, TabStop = true };
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripComboBox selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 8 };
    private readonly System.Windows.Forms.Timer roamTimer = new() { Interval = 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private AddressRoaming roaming = new();
    private bool probing;
    private string? currentAddress;
    private long lastInput = Environment.TickCount64, connectionVersion;
    private readonly DeviceStore store = new(DeviceStore.DefaultPath);
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private List<Device> devices = [];
    private Device? device;
    private bool persistDevice, connecting, closing, fullRange;
    private readonly PointerMotion pointerMotion;
    private readonly LatencySamples presentationWork = new(), decodedToPresent = new(), receiptToPresent = new();
    private int renderQueued;
    private long lastPresent, presentationPauses;
    private readonly LatencySamples presentationGap = new();
    private string? password;
    private PendingCredential? pendingPassword;
    private EngineProcess? engine;
    private KeyboardCapture? keyboard;
    private VideoDecoder? decoder;
    private AudioPlayer? audio;
    private bool audioEnabled, deviceAudioBusy;
    private bool? deviceAudio; // the JetKVM's own audio setting; null while unknown
    private VideoRenderer? renderer;
    private byte buttons;
    private int attempts;
    private readonly ScrollAccumulator scroll = new();
    private readonly ToolStripMenuItem scrollMenu = new("Scroll");
    private readonly ToolStripMenuItem invertScrollMenu = new("Invert scroll direction");
    private long displayed, lastDisplayCount;
    private int receivedUnits;
    private int lastVideoWidth, lastVideoHeight, resolutionChanges;
    private int addressMoves, roamReconnects;
    private bool frameForSession, rendererLost;
    private double nextRendererRetry;
    private int rendererRecoveries, stressStep;
    private long displayedAfterRestart;
    private long displayedWhileMinimized, displayedAfterRestore, displayedAfterRecovery, stressMark;
    protected override bool ShowWithoutActivation => args.Contains("--window-stress");
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    private double fps, latency, lastFpsTime;
    private string phase = "idle", codec = "—", error = "";
    private string? reportPath;
    private int diagnosticSeconds;
    private readonly ToolStripMenuItem sessionMenu = new("Session");
    private readonly ToolStripMenuItem qualityMenu = new("Quality");
    private readonly ToolStripMenuItem audioMenu = new("Receive audio");
    private readonly ToolStripMenuItem deviceAudioMenu = new("JetKVM audio output");
    private readonly List<Form> toolWindows = [];
    public event Action? NewWindowRequested;
    private bool ViewOnly => args.Contains("--view-only");
    private string? Value(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();

    public MainForm(string[] args)
    {
        this.args = args;
        pointerMotion = new((x, y, mask) => engine?.SendInput(Protocol.AbsolutePointer(x, y, mask)));
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "BlitzKVM Windows"; ClientSize = new(1152, 760); MinimumSize = new(640, 400);
        var menu = new MenuStrip();
        var devicesMenu = new ToolStripMenuItem("Devices");
        devicesMenu.DropDownItems.Add("Add device…", null, async (_, _) => await EditDevice(false));
        devicesMenu.DropDownItems.Add("Edit selected…", null, async (_, _) => await EditDevice(true));
        devicesMenu.DropDownItems.Add("Connect", null, async (_, _) => await ConnectSelected());
        devicesMenu.DropDownItems.Add("New session window", null, (_, _) => { ReleaseCapture(); NewWindowRequested?.Invoke(); });
        devicesMenu.DropDownItems.Add("Disconnect", null, async (_, _) => { ReleaseCapture(); if (engine is not null) await Action(new("disconnect")); });
        sessionMenu.DropDownItems.Add("Send Ctrl+Alt+Del", null, async (_, _) => await SendCad()).Tag = "control";
        sessionMenu.DropDownItems.Add("Paste as keystrokes…", null, async (_, _) =>
        {
            ReleaseCapture(); var text = Dialogs.Text(this, "Paste as keystrokes", "Text to type on the remote computer");
            if (text is not null) { var result = await Action(new("paste") { Text = text }); if (result is { } r && r.TryGetProperty("invalid", out var invalid)) MessageBox.Show(this, "Characters not typed: " + invalid.GetString(), "Paste"); }
        }).Tag = "control";
        sessionMenu.DropDownItems.Add("Request keyframe", null, async (_, _) => await Action(new("requestKeyframe")));
        sessionMenu.DropDownItems.Add("Reconnect", null, async (_, _) => { if (device is not null) await ConnectDevice(device, password, persistDevice); });
        qualityMenu.DropDownItems.Add("Auto", null, async (_, _) => await SetQuality(null));
        foreach (string level in new[] { "minimal", "low", "balanced", "high", "maximum" })
            qualityMenu.DropDownItems.Add(level, null, async (_, _) => await SetQuality(level));
        sessionMenu.DropDownItems.Add(qualityMenu);
        audioMenu.Click += async (_, _) => await SetReceiveAudio(!audioEnabled);
        deviceAudioMenu.Click += async (_, _) => { if (deviceAudio is { } on) await SetDeviceAudio(!on); };
        deviceAudioMenu.ToolTipText = "The JetKVM's own audio setting (saved on the device). Receive audio plays it on this PC.";
        sessionMenu.DropDownItems.Add(audioMenu); sessionMenu.DropDownItems.Add(deviceAudioMenu);
        sessionMenu.DropDownItems.Add("Virtual media…", null, (_, _) => ShowTool(e => new MediaForm(e))).Tag = "control";
        sessionMenu.DropDownItems.Add("Serial console…", null, (_, _) => ShowTool(e => new SerialForm(e))).Tag = "control";
        invertScrollMenu.Click += async (_, _) => await SetScroll(!scroll.Invert, scroll.Sensitivity);
        scrollMenu.DropDownItems.Add(invertScrollMenu);
        scrollMenu.DropDownItems.Add(new ToolStripSeparator());
        scrollMenu.DropDownItems.Add(new ToolStripLabel("Sensitivity") { Enabled = false });
        foreach (double factor in ScrollAccumulator.Sensitivities)
            scrollMenu.DropDownItems.Add(new ToolStripMenuItem(factor == 1 ? "1x (default)" : $"{factor:0.##}x", null, async (_, _) => await SetScroll(scroll.Invert, factor)) { Tag = factor });
        scrollMenu.DropDownOpening += (_, _) => RefreshScrollMenu();
        sessionMenu.DropDownItems.Add(scrollMenu);
        sessionMenu.DropDownItems.Add("Release capture", null, (_, _) => ReleaseCapture());
        var diagnosticsMenu = new ToolStripMenuItem("Diagnostics");
        loggingMenu.CheckedChanged += (_, _) => debugLog.SetEnabled(loggingMenu.Checked);
        diagnosticsMenu.DropDownItems.Add(loggingMenu);
        diagnosticsMenu.DropDownItems.Add("Mark a video stall", null, (_, _) => debugLog.Record("user_stall_marker"));
        diagnosticsMenu.DropDownItems.Add("Open log folder", null, (_, _) =>
        {
            try { Directory.CreateDirectory(debugLog.DirectoryPath); Process.Start(new ProcessStartInfo(debugLog.DirectoryPath) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.GetType().Name, "Could not open logs"); }
        });
        menu.Items.AddRange([devicesMenu, sessionMenu, diagnosticsMenu, new ToolStripLabel("Device:"), selector]);
        selector.SelectedIndexChanged += (_, _) => { if (!connecting) ReleaseCapture(); };
        menu.MenuActivate += (_, _) => ReleaseCapture();
        var strip = new StatusStrip(); strip.Items.Add(status);
        Controls.Add(video); Controls.Add(strip); Controls.Add(menu); MainMenuStrip = menu;
        video.Resize += (_, _) => { if (!closing && renderer is not null && video.Width > 0 && video.Height > 0) { try { renderer.Resize(video.Width, video.Height); } catch (Exception ex) { error = ex.Message; rendererLost = true; ReleaseCapture(); } } };
        video.MouseDown += (_, e) => Pointer(e, true, false);
        video.MouseUp += (_, e) => Pointer(e, false, true);
        video.MouseMove += (_, e) => Pointer(e, false, false);
        video.MouseLeave += (_, _) => RestoreCursor();
        video.MouseCaptureChanged += (_, _) => { if (!video.Capture && buttons != 0) ReleaseCapture(); };
        video.MouseWheel += (_, e) => Wheel(e.Delta, false);
        video.HorizontalWheel = delta => Wheel(delta, true);
        Deactivate += (_, _) => ReleaseCapture();
        timer.Tick += (_, _) => { pointerMotion.Flush(); TickVideo(); };
        roamTimer.Tick += async (_, _) => await Roam();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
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
            loggingMenu.Checked = args.Contains("--verbose-logging");
            debugHeartbeat = new System.Threading.Timer(_ => LogHeartbeat(), null, 1000, 1000);
            reportPath = Value("--report"); int.TryParse(Value("--seconds"), out diagnosticSeconds);
            renderer = new(video.Handle, video.Width, video.Height, debugLog);
            int.TryParse(Value("--decode-delay-ms"), out int decodeDelay);
            decoder = new(Value("--ffmpeg") ?? Environment.GetEnvironmentVariable("BLITZKVM_FFMPEG") ?? AppContext.BaseDirectory, !args.Contains("--software"), decodeDelay, debugLog);
            decoder.KeyframeNeeded += () => { if (engine?.Connected == true) _ = Action(new("requestKeyframe")); };
            decoder.FrameReady += () =>
            {
                // Wake presentation immediately; one pending UI callback is enough
                // because the decoder retains only its newest completed frame.
                if (Interlocked.Exchange(ref renderQueued, 1) == 0)
                    Post(() => { Interlocked.Exchange(ref renderQueued, 0); TickVideo(); });
            };
            decoder.Diagnostic += message => Post(() => error = message);
            audio = new(args.Contains("--audio-muted"));
            audioEnabled = audioMenu.Checked = args.Contains("--audio"); audio.SetEnabled(audioEnabled);
            audio.Diagnostic += message => Post(() => error = message);
            try { devices = await store.LoadAsync(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not load devices"); }
            RefreshSelector(); timer.Start(); roamTimer.Start();
            if (Value("--addresses") is { } addressList)
            {
                await ConnectDevice(new Device { Name = "JetKVM", Addresses = addressList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Device.NormalizeAddress).ToArray() }, Environment.GetEnvironmentVariable("BLITZKVM_PASSWORD"), false);
            }
            else if (Value("--address") is { } address)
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
        try { await store.UpsertAsync(edited); devices = await store.LoadAsync(); RefreshSelector(); selector.SelectedIndex = devices.FindIndex(d => d.Id == edited.Id); }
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
    private async Task ConnectDevice(Device selected, string? secret, bool persist, string? preferredAddress = null)
    {
        if (connecting || closing) return;
        debugLog.Record("connect_start", new { viewOnly = ViewOnly });
        connecting = true; connectionVersion++; frameForSession = false; ReleaseCapture(); decoder?.Reset(); error = ""; phase = "connecting";
        try
        {
            keyboard?.Dispose(); keyboard = null;
            foreach (var window in toolWindows.ToArray()) window.Close();
            if (engine is not null) { var previous = engine; engine = null; await previous.DisposeAsync(); }
            decoder?.Reset(); frameForSession = false;
            try { renderer?.Clear(); } catch (Exception ex) { error = ex.Message; rendererLost = true; }
            selected = selected with { Addresses = selected.Addresses.Select(Device.NormalizeAddress).ToArray() };
            if (device?.Id != selected.Id)
            {
                roaming = new(); pendingPassword = null;
                audioEnabled = selected.ReceiveAudio || (!persist && args.Contains("--audio")); audio?.SetEnabled(audioEnabled);
            }
            deviceAudio = null;
            device = selected; password = secret; persistDevice = persist;
            scroll.Invert = selected.InvertScroll; scroll.Sensitivity = selected.ScrollSensitivity; scroll.Reset();
            Text = "BlitzKVM Windows — " + selected.Name;
            var current = new EngineProcess(Value("--engine") ?? Environment.GetEnvironmentVariable("BLITZKVM_ENGINE") ?? Path.Combine(AppContext.BaseDirectory, "blitzkvm-engine.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitzKvm", "logs", $"engine-{selected.Id:N}-{windowId:N}.log"), ViewOnly);
            engine = current;
            keyboard = new(current, () => { debugLog.Record("capture_released"); pointerMotion.Reset(); buttons = 0; video.Capture = false; RestoreCursor(); });
            keyboard.InputActivity += () => lastInput = Environment.TickCount64;
            current.VideoReceived += unit =>
            {
                if (!ReferenceEquals(engine, current)) return;
                if (args.Contains("--inject-decode-error") && Interlocked.Increment(ref receivedUnits) == 60)
                    decoder?.Submit(unit with { Keyframe = true, AnnexB = [0, 0, 0, 1, 0xff, 0xff, 0xff] });
                else decoder?.Submit(unit);
            };
            current.SnapshotChanged += snap => Post(() => { if (ReferenceEquals(engine, current)) OnSnapshot(snap); });
            current.Restarted += () => Post(() => { debugLog.Record("helper_restart"); frameForSession = false; ReleaseCapture(); decoder?.Reset(); });
            current.AudioReceived += packet => { if (ReferenceEquals(engine, current)) audio?.Receive(packet); };
            current.Diagnostic += text => Post(() => { debugLog.Record("helper_diagnostic"); error = text; });
            await current.StartAsync();
            IEnumerable<string> ordered = roaming.Order(selected.Addresses, Environment.TickCount64);
            if (preferredAddress is not null) ordered = new[] { preferredAddress }.Concat(ordered.Where(a => a != preferredAddress));
            foreach (string address in ordered)
            {
                currentAddress = address;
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
                        ClientRefresh = false, Audio = audioEnabled, EnableDeviceAudio = !ViewOnly && audioEnabled && selected.AutoDeviceAudio == true
                    });
                    var snapshot = await reached.Task.WaitAsync(TimeSpan.FromSeconds(18));
                    if (snapshot.Phase == "connected") return;
                    // Stop address fallback on authentication/identity/trust failures.
                    return;
                }
                catch (TimeoutException)
                {
                    if (await AddressProbe.AnswersAsync(address, selected.DeviceID, selected.CertSHA256, lifetime.Token)) roaming.Failed(address, Environment.TickCount64);
                    error = "Address timed out; trying next configured address";
                }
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
        if (changed) debugLog.Record("session_phase", new { phase = phase is "connected" or "connecting" or "disconnected" or "auth_failed" or "fatal_error" or "idle" or "other_session" ? phase : "other" });
        if (phase != "connected")
        {
            ReleaseCapture();
            if (changed) { frameForSession = false; decoder?.Reset(); audio?.Reset(); deviceAudio = null; }
        }
        if (phase == "connected" && changed) { error = ""; _ = RefreshDeviceAudio(); }
        if (phase == "connected" && device is not null)
        {
            device = device with { DeviceID = snapshot.DeviceID ?? device.DeviceID, CertSHA256 = snapshot.CertSHA256 ?? device.CertSHA256 };
            try
            {
                if (persistDevice)
                {
                    if (pendingPassword?.ForAuthenticatedConnection(device.Id, password, snapshot.Phase) is { } acceptedPassword) Credentials.Write(device.Id, acceptedPassword);
                    pendingPassword = null;
                    int index = devices.FindIndex(d => d.Id == device.Id);
                    if (index >= 0 && devices[index] != device)
                    {
                        var trusted = device; devices[index] = trusted;
                        await store.UpdateAsync(trusted.Id, d => d with { DeviceID = trusted.DeviceID, CertSHA256 = trusted.CertSHA256 });
                    }
                }
            }
            catch (Exception ex) { error = "Could not save trusted device: " + ex.Message; }
        }
        if (!changed || diagnosticSeconds > 0 || device is null) return;
        if (phase == "auth_failed" && !snapshot.Status.Contains("locked", StringComparison.OrdinalIgnoreCase))
        {
            var text = Dialogs.Text(this, "Device password", "Enter the JetKVM access password", true);
            if (text is not null) { password = text; pendingPassword = new(device.Id, text); await WaitAndReconnect(); }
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
        var session = engine; var selectedId = device.Id;
        ReleaseCapture();
        if (await Action(level is null ? new("setAutoQuality") { AutoQuality = true } : new("setQualityLevel") { QualityLevel = level }) is null || !ReferenceEquals(session, engine) || device?.Id != selectedId) return;
        device = device with { AutoQuality = level is null, QualityLevel = level };
        if (persistDevice) { int i = devices.FindIndex(d => d.Id == device.Id); if (i >= 0) devices[i] = device; try { await store.UpdateAsync(device.Id, d => d with { AutoQuality = level is null, QualityLevel = level }); } catch (Exception ex) { error = ex.Message; } }
    }
    private void RefreshScrollMenu()
    {
        invertScrollMenu.Checked = scroll.Invert;
        foreach (ToolStripItem item in scrollMenu.DropDownItems)
            if (item is ToolStripMenuItem { Tag: double factor } choice) choice.Checked = factor == scroll.Sensitivity;
    }
    // Local preference only: nothing is sent to the device. Saved per device when the device is saved.
    private async Task SetScroll(bool invert, double sensitivity)
    {
        scroll.Invert = invert; scroll.Sensitivity = sensitivity; scroll.Reset(); RefreshScrollMenu();
        await SaveDevice(d => d with { InvertScroll = scroll.Invert, ScrollSensitivity = scroll.Sensitivity });
    }
    // Applies a local preference to the current device and, for a saved device, to the store.
    private async Task SaveDevice(Func<Device, Device> change)
    {
        if (device is null) return;
        device = change(device);
        if (!persistDevice) return;
        var id = device.Id; int i = devices.FindIndex(d => d.Id == id); if (i >= 0) devices[i] = change(devices[i]);
        try { await store.UpdateAsync(id, change); } catch (Exception ex) { error = ex.Message; }
    }
    private async Task RefreshDeviceAudio()
    {
        var session = engine; if (ViewOnly || session?.Connected != true) return;
        bool? state = DeviceAudio.Parse(await Action(DeviceAudio.Get()));
        if (ReferenceEquals(session, engine) && session.Connected) deviceAudio = state;
    }
    // Receive audio: play the device's audio on this PC (saved per device). If the JetKVM's
    // own audio is off there is nothing to play, so offer once per device to turn it on.
    private async Task SetReceiveAudio(bool on)
    {
        ReleaseCapture(); audioEnabled = on; audio?.SetEnabled(on);
        await SaveDevice(d => d with { ReceiveAudio = on });
        if (on && deviceAudio == false && !ViewOnly && device is not null && device.AutoDeviceAudio != false)
        {
            bool turnOn = device.AutoDeviceAudio == true || MessageBox.Show(this,
                "The JetKVM's own audio output is off, so there is nothing to play.\n\nTurn it on? This changes the JetKVM's saved audio setting. You can turn it off again from Session → JetKVM audio output.",
                "JetKVM audio is off", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            if (turnOn) { await SetDeviceAudio(true); return; }
            await SaveDevice(d => d with { AutoDeviceAudio = false });
        }
        if (engine?.Connected == true) await Action(new("setAudio") { Audio = on });
    }
    // The JetKVM's own (persisted) audio setting. The user's last choice is remembered per device
    // so later connections neither turn it back on nor ask again.
    private async Task SetDeviceAudio(bool on)
    {
        var session = engine;
        if (ViewOnly || session?.Connected != true || device is null || deviceAudioBusy) return;
        ReleaseCapture(); deviceAudioBusy = true;
        try
        {
            if (await Action(DeviceAudio.Set(on)) is null) return;
            bool? state = DeviceAudio.Parse(await Action(DeviceAudio.Get()));
            if (!ReferenceEquals(session, engine)) return;
            deviceAudio = state;
            await SaveDevice(d => d with { AutoDeviceAudio = on });
            if (on && state == false)
                MessageBox.Show(this, "The JetKVM kept its audio off because its USB audio function is disabled. Turn on audio in the JetKVM's USB device settings, then try again.", "JetKVM audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (on && state == true && audioEnabled)
                await ConnectDevice(device, password, persistDevice); // the device only sends audio to a new connection
        }
        finally { deviceAudioBusy = false; }
    }
    private async Task SendCad()
    {
        ReleaseCapture(); var session = engine; if (session?.Connected != true || ViewOnly) return;
        foreach (byte key in new byte[] { 0xe0, 0xe2, 0x4c }) session.SendInput(Protocol.Key(key, true));
        await Task.Delay(120);
        foreach (byte key in new byte[] { 0x4c, 0xe2, 0xe0 }) session.SendInput(Protocol.Key(key, false));
        await Task.Delay(30); await session.ReleaseAllAsync();
    }
    private void ReleaseCapture()
    {
        pointerMotion.Reset(); keyboard?.Release(); buttons = 0; video.Capture = false; scroll.Reset(); RestoreCursor();
    }
    private void ShowTool(Func<EngineProcess, Form> create)
    {
        ReleaseCapture(); if (engine?.Connected != true || ViewOnly) return;
        var window = create(engine); toolWindows.Add(window);
        window.FormClosed += (_, _) => toolWindows.Remove(window);
        window.Show(this);
    }
    private void RestoreCursor() => video.Cursor = Cursors.Default;
    private void NetworkChanged(object? sender, EventArgs e) => Post(() => roaming.NetworkChanged(Environment.TickCount64));
    private async Task Roam()
    {
        if (closing || connecting || probing || device is null || engine is null || engine.ProcessId is null) return;
        var selected = device; var policy = roaming; long version = connectionVersion;
        string state = engine.Snapshot.Phase;
        if (!policy.Due(selected.Addresses, currentAddress, state, Environment.TickCount64)) return;
        probing = true;
        try
        {
            var ordered = policy.Order(selected.Addresses, Environment.TickCount64)
                .Where(a => string.IsNullOrEmpty(selected.CertSHA256) || new Uri(a).Scheme == "https");
            string? answer = await AddressProbe.FirstAsync(ordered, selected.DeviceID, selected.CertSHA256, lifetime.Token);
            if (closing || connecting || version != connectionVersion || !ReferenceEquals(policy, roaming) || engine is null || engine.ProcessId is null) return;
            bool idle = keyboard?.HasHeldKeys != true && buttons == 0 && !engine.Snapshot.PasteInProgress && toolWindows.Count == 0 && Environment.TickCount64 - lastInput >= 2000;
            var decision = policy.Decide(selected.Addresses, currentAddress, engine.Snapshot.Phase, answer, idle, Environment.TickCount64);
            if (decision.Action == RoamingAction.Move && decision.Address is { } target) { addressMoves++; await ConnectDevice(selected, password, persistDevice, target); }
            else if (decision.Action == RoamingAction.Reconnect) { roamReconnects++; await Action(new("reconnect")); }
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex) { error = "Address probe: " + ex.Message; }
        finally { probing = false; }
    }
    private void Pointer(MouseEventArgs e, bool down, bool up)
    {
        if (engine?.Connected != true || ViewOnly || renderer is null || !frameForSession || rendererLost) return;
        var rect = renderer.Layout;
        if (down && !rect.Contains(e.X, e.Y)) return;
        if (down && rect.Contains(e.X, e.Y))
        {
            try { video.Focus(); keyboard?.Capture(device?.ReleaseGesture ?? ReleaseGesture.ControlAlt); debugLog.Record("capture_started"); }
            catch (Exception ex) { error = ex.Message; ReleaseCapture(); return; }
        }
        if (keyboard?.Captured != true) return;
        lastInput = Environment.TickCount64;
        // HDMI video can omit the target's hardware cursor. A native local pointer
        // stays visible and responds immediately, independently of stream latency.
        video.Cursor = rect.Contains(e.X, e.Y) ? Cursors.Cross : Cursors.Default;
        byte bit = e.Button switch { MouseButtons.Left => 1, MouseButtons.Right => 2, MouseButtons.Middle => 4, MouseButtons.XButton1 => 8, MouseButtons.XButton2 => 16, _ => 0 };
        if (down) { buttons |= bit; video.Capture = true; keyboard.CancelGesture(); }
        if (up) buttons &= (byte)~bit;
        if (rect.Absolute(e.X, e.Y) is { } p)
        {
            if (down || up) pointerMotion.Transition(p.X, p.Y, buttons);
            else pointerMotion.Move(p.X, p.Y, buttons);
        }
        if (up && buttons == 0) video.Capture = false;
    }
    private void Wheel(int delta, bool horizontal)
    {
        if (keyboard?.Captured != true || engine?.Connected != true) return;
        pointerMotion.Flush();
        keyboard.CancelGesture();
        lastInput = Environment.TickCount64;
        var (x, y) = scroll.Add(delta, horizontal);
        if (x != 0 || y != 0) engine.SendInput(Protocol.Wheel(y, x));
    }
    private void TickVideo()
    {
        Volatile.Write(ref lastUiTick, Stopwatch.GetTimestamp());
        if (rendererLost && watch.Elapsed.TotalSeconds >= nextRendererRetry && video.Width > 0 && video.Height > 0)
        {
            ReleaseCapture();
            try
            {
                var previous = renderer; renderer = null; previous?.Dispose();
                renderer = new(video.Handle, video.Width, video.Height, debugLog); rendererLost = false; frameForSession = false; decoder?.Reset(); error = ""; rendererRecoveries++; debugLog.Record("renderer_recovered", new { rendererRecoveries });
            }
            catch (Exception ex) { error = "Renderer recovery: " + ex.Message; nextRendererRetry = watch.Elapsed.TotalSeconds + 2; }
        }
        if (args.Contains("--window-stress")) StressWindow();
        using var frame = decoder?.TakeLatest();
        if (frame is not null && renderer is not null && WindowState != FormWindowState.Minimized)
        {
            try
            {
                long renderStarted = Stopwatch.GetTimestamp();
                if (debugLog.Enabled) debugLog.Record("present_begin", new { frame.Unit.Timestamp });
                renderer.Draw(frame); displayed++; if (engine?.RestartCount > 0) displayedAfterRestart++; frameForSession = true; codec = frame.Unit.Codec == 2 ? "H.265" : "H.264"; fullRange = frame.FullRange;
                long presented = Stopwatch.GetTimestamp();
                if (lastPresent != 0)
                {
                    double gap = Stopwatch.GetElapsedTime(lastPresent, presented).TotalMilliseconds;
                    presentationGap.Add(gap); if (gap >= 250) presentationPauses++;
                }
                lastPresent = presented;
                presentationWork.Add(Stopwatch.GetElapsedTime(renderStarted, presented).TotalMilliseconds);
                decodedToPresent.Add(Stopwatch.GetElapsedTime(frame.ReadyAt).TotalMilliseconds);
                if (lastVideoWidth != 0 && (lastVideoWidth != frame.Width || lastVideoHeight != frame.Height)) resolutionChanges++;
                lastVideoWidth = frame.Width; lastVideoHeight = frame.Height;
                latency = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L - frame.Unit.ReceivedUnixNano) / 1e6);
                receiptToPresent.Add(latency);
                if (debugLog.Enabled) debugLog.Record("present_end", new { frame.Unit.Timestamp, displayed, receiptMs = latency, workMs = Stopwatch.GetElapsedTime(renderStarted).TotalMilliseconds,
                    readyMs = Stopwatch.GetElapsedTime(frame.ReadyAt).TotalMilliseconds, frame.Width, frame.Height, frame.Hardware });
            }
            catch (Exception ex) { debugLog.Record("present_error", new { type = ex.GetType().Name, ex.HResult }); error = "Render: " + ex.Message; rendererLost = true; ReleaseCapture(); }
        }
        double now = watch.Elapsed.TotalSeconds;
        if (now - lastFpsTime >= 1) { fps = (displayed - lastDisplayCount) / (now - lastFpsTime); lastDisplayCount = displayed; lastFpsTime = now; }
        sessionMenu.Enabled = engine is not null; qualityMenu.Enabled = engine?.Connected == true && !ViewOnly;
        audioMenu.Enabled = engine?.Connected == true; audioMenu.Checked = audioEnabled;
        deviceAudioMenu.Enabled = engine?.Connected == true && !ViewOnly && deviceAudio is not null && !deviceAudioBusy; deviceAudioMenu.Checked = deviceAudio == true;
        deviceAudioMenu.Text = deviceAudio is null && engine?.Connected == true ? (ViewOnly ? "JetKVM audio output (view only)" : "JetKVM audio output (unavailable)") : "JetKVM audio output";
        foreach (ToolStripItem item in sessionMenu.DropDownItems) if (item.Tag is "control") item.Enabled = engine?.Connected == true && !ViewOnly;
        status.Text = $"{(debugLog.Failure is not null ? "LOG ERROR " : debugLog.Enabled ? "LOGGING " : "")}{phase}  |  {codec} {decoder?.Mode}  |  {fps:F1} fps · {presentationPauses} pauses · {decoder?.QueueOverflows ?? 0} resets  |  receipt→present {latency:F1} ms  |  {(ViewOnly ? "View only" : !frameForSession ? "Waiting for video" : keyboard?.Captured == true ? "Captured · release " + device?.ReleaseGesture : "Click video to capture")}  {error}";
        if (diagnosticSeconds > 0 && watch.Elapsed.TotalSeconds >= diagnosticSeconds) Close();
    }
    // Diagnostic only: exercises resize, non-activating minimize/restore and a forced
    // renderer loss so native presentation recovery can be checked without stealing focus.
    private void StressWindow()
    {
        double t = watch.Elapsed.TotalSeconds;
        if (stressStep == 0 && t >= 3 && displayed > 0) { SetBounds(Left, Top, 1100, 700); stressStep++; }
        else if (stressStep == 1 && t >= 4) { SetBounds(Left, Top, 640, 420); stressStep++; }
        else if (stressStep == 2 && t >= 5) { SetBounds(Left, Top, 1500, 900); stressStep++; }
        else if (stressStep == 3 && t >= 6) { ShowWindow(Handle, 7); stressMark = displayed; stressStep++; }
        else if (stressStep == 4 && t >= 8) { displayedWhileMinimized = displayed - stressMark; ShowWindow(Handle, 4); stressMark = displayed; stressStep++; }
        else if (stressStep == 5 && t >= 10) { displayedAfterRestore = displayed - stressMark; rendererLost = true; stressMark = displayed; stressStep++; }
        else if (stressStep == 6 && t >= 13) { displayedAfterRecovery = displayed - stressMark; stressStep++; }
    }
    private void LogHeartbeat()
    {
        if (!debugLog.Enabled) return;
        using var process = Process.GetCurrentProcess();
        var currentDecoder = decoder;
        debugLog.Record("heartbeat", new { uiIdleMs = Stopwatch.GetElapsedTime(Volatile.Read(ref lastUiTick)).TotalMilliseconds,
            displayed = Interlocked.Read(ref displayed), received = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.Received),
            decoded = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.Decoded),
            dropped = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.Dropped),
            overflows = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.QueueOverflows),
            arrivalPauses = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.ArrivalPauses),
            decodedPauses = currentDecoder is null ? 0 : Interlocked.Read(ref currentDecoder.DecodedPauses),
            presentationPauses = Interlocked.Read(ref presentationPauses),
            inputQueue = engine?.InputQueueTiming, network = engine?.TransportStats,
            cpuMs = process.TotalProcessorTime.TotalMilliseconds, workingSetBytes = process.WorkingSet64,
            managedBytes = GC.GetTotalMemory(false), gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2) });
    }
    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closing) return;
        e.Cancel = true; closing = true; if (debugHeartbeat is not null) await debugHeartbeat.DisposeAsync(); debugLog.Record("window_closing"); timer.Stop(); roamTimer.Stop(); lifetime.Cancel(); NetworkChange.NetworkAddressChanged -= NetworkChanged; ReleaseCapture(); keyboard?.Dispose();
        foreach (var window in toolWindows.ToArray()) window.Close();
        if (engine is not null) await engine.DisposeAsync();
        var report = new { connected = phase == "connected", displayed, decoded = decoder?.Decoded, dropped = decoder?.Dropped, decodeErrors = decoder?.Errors, mode = decoder?.Mode, codec, fullRange, videoWidth = lastVideoWidth, videoHeight = lastVideoHeight, resolutionChanges, receiptToPresentMs = latency, receiptToPresent = receiptToPresent.Snapshot(), decodedToPresent = decodedToPresent.Snapshot(), presentationWork = presentationWork.Snapshot(), presentationGap = presentationGap.Snapshot(), presentationPauses, receiptToDecoded = decoder?.ReceiptToDecoded.Snapshot(), decodeWork = decoder?.DecodeWork.Snapshot(), receivedUnits = decoder?.Received, queueOverflows = decoder?.QueueOverflows, arrivalPauses = decoder?.ArrivalPauses, decodedPauses = decoder?.DecodedPauses, keyframeRequests = decoder?.KeyframeRequests, arrivalGap = decoder?.ArrivalGap.Snapshot(), decodedGap = decoder?.DecodedGap.Snapshot(), queueWait = decoder?.QueueWait.Snapshot(), pointerMovesCoalesced = pointerMotion.Coalesced, inputQueue = engine?.InputQueueTiming, network = engine?.TransportStats, attempts, addressMoves, roamReconnects, addressIndex = device is null ? -1 : Array.IndexOf(device.Addresses, currentAddress), restarts = engine?.RestartCount, displayedAfterRestart, audioPackets = audio?.DecodedPackets, audioSamples = audio?.Samples, audioErrors = audio?.Errors, audioCodec = audio?.Codec, audioPeak = audio?.Peak, stressStep, displayedWhileMinimized, displayedAfterRestore, rendererRecoveries, displayedAfterRecovery, error };
        decoder?.Dispose(); audio?.Dispose(); renderer?.Dispose(); await debugLog.DisposeAsync(); timer.Dispose(); roamTimer.Dispose(); lifetime.Dispose();
        if (reportPath is not null) { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!); await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report)); }
        if (diagnosticSeconds > 0 && (!report.connected || displayed == 0)) Environment.ExitCode = 1;
        if (args.Contains("--window-stress") && (stressStep < 7 || displayedWhileMinimized != 0 || displayedAfterRestore == 0 || rendererRecoveries == 0 || displayedAfterRecovery == 0)) Environment.ExitCode = 1;
        Close();
    }
}
