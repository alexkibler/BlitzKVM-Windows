using System.Text.Json;
using System.Text.Json.Nodes;
using BlitzKvm.Core;

namespace BlitzKvm.App;

internal sealed class SerialForm : Form
{
    private readonly EngineProcess engine;
    private readonly TextBox output = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 10) };
    private readonly TextBox input = new() { Width = 430 };
    private readonly Label notice = new() { AutoSize = true };
    private readonly Button send = new() { Text = "Send" };
    private readonly Button enable = new() { Text = "Enable serial", AutoSize = true };
    private readonly ComboBox baud = new() { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 75 };
    private readonly SerialText filter = new();
    private readonly object gate = new();
    private string pending = "";
    private JsonElement? settings;
    public SerialForm(EngineProcess engine)
    {
        this.engine = engine; Text = "Serial console"; Width = 850; Height = 520;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40 };
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40 };
        foreach (int rate in new[] { 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 }) baud.Items.Add(rate);
        toolbar.Controls.AddRange([enable, baud, notice]);
        var ctrlC = new Button { Text = "Ctrl+C" }; var ctrlD = new Button { Text = "Ctrl+D" };
        row.Controls.AddRange([input, send, ctrlC, ctrlD]); Controls.Add(output); Controls.Add(row); Controls.Add(toolbar);
        send.Click += async (_, _) => { string text = input.Text; input.Clear(); await Execute(new("serialSend") { Text = text + Terminator() }); };
        input.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; send.PerformClick(); } };
        ctrlC.Click += async (_, _) => await Execute(new("serialSend") { Text = "\u0003" });
        ctrlD.Click += async (_, _) => await Execute(new("serialSend") { Text = "\u0004" });
        enable.Click += async (_, _) => await Execute(new("setExtension") { Text = "serial-console" });
        baud.SelectionChangeCommitted += async (_, _) =>
        {
            if (settings is null) return;
            var node = JsonNode.Parse(settings.Value.GetRawText())!.AsObject(); node["BaudRate"] = (int)baud.SelectedItem!;
            await Execute(new("setSerialSettings") { Params = JsonSerializer.SerializeToElement(node) });
        };
        engine.EventReceived += OnEvent; engine.SnapshotChanged += OnSnapshot;
        refresh.Tick += (_, _) =>
        {
            string text; lock (gate) { text = pending; pending = ""; }
            if (text.Length == 0) return;
            output.AppendText(text);
            if (output.TextLength > 524288) output.Text = output.Text[^393216..];
            output.SelectionStart = output.TextLength; output.ScrollToCaret();
        };
        Shown += (_, _) => { OnSnapshot(engine.Snapshot); refresh.Start(); };
        FormClosed += (_, _) => { engine.EventReceived -= OnEvent; engine.SnapshotChanged -= OnSnapshot; refresh.Stop(); refresh.Dispose(); };
    }
    private string Terminator()
    {
        if (settings is { } s && s.TryGetProperty("Terminator", out var t) && t.TryGetProperty("Value", out var v)) return v.GetString() ?? "\n";
        return "\n";
    }
    private async Task Execute(EngineCommand command)
    {
        try { await engine.RunAsync(command); notice.Text = ""; }
        catch (Exception ex) { if (!IsDisposed) notice.Text = ex.Message; }
    }
    private void OnEvent(JsonElement evt)
    {
        if (!evt.TryGetProperty("type", out var type) || type.GetString() != "serial" || !evt.TryGetProperty("text", out var text)) return;
        lock (gate)
        {
            pending += filter.Feed(text.GetString() ?? "");
            if (pending.Length > 524288) pending = pending[^393216..];
        }
    }
    private void OnSnapshot(SessionSnapshot snapshot)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() =>
        {
            if (IsDisposed) return;
            bool active = snapshot.ActiveExtension == "serial-console" && snapshot.Phase == "connected";
            input.Enabled = send.Enabled = active && !engine.ViewOnly;
            enable.Enabled = snapshot.Phase == "connected" && !active && !engine.ViewOnly;
            settings = snapshot.SerialSettings; baud.Enabled = active && settings is not null && !engine.ViewOnly;
            if (settings is { } s && s.TryGetProperty("BaudRate", out var rate)) baud.SelectedItem = rate.GetInt32();
            notice.Text = snapshot.SerialConsoleError ?? (active ? "Connected" : "Serial extension is off");
        }); } catch (InvalidOperationException) { }
    }
}
