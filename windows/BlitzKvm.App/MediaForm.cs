using System.Text.Json;
using BlitzKvm.Core;

namespace BlitzKvm.App;

internal sealed class MediaForm : Form
{
    private readonly EngineProcess engine;
    private readonly ListView files = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
    private readonly Label notice = new() { Dock = DockStyle.Bottom, Height = 45 };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 20, Maximum = 1000 };
    private readonly Button upload = new() { Text = "Upload image…", AutoSize = true };
    private readonly Button cancel = new() { Text = "Cancel upload", AutoSize = true, Enabled = false };
    private readonly ComboBox mode = new() { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
    private long? uploadId;
    public MediaForm(EngineProcess engine)
    {
        this.engine = engine; Text = "Virtual media"; Width = 740; Height = 460;
        files.Columns.Add("Filename", 410); files.Columns.Add("Bytes", 160);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42 };
        var refresh = new Button { Text = "Refresh" }; var mount = new Button { Text = "Mount" }; var eject = new Button { Text = "Eject" };
        mode.Items.AddRange(["CDROM", "Disk"]); mode.SelectedIndex = 0;
        bar.Controls.AddRange([refresh, upload, cancel, mode, mount, eject]);
        Controls.Add(files); Controls.Add(progress); Controls.Add(notice); Controls.Add(bar);
        refresh.Click += async (_, _) => await RefreshFiles();
        upload.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "Select image to upload", Filter = "Disk images|*.iso;*.img|All files|*.*" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            upload.Enabled = false; cancel.Enabled = true; progress.Value = 0;
            string outcome = "Upload complete";
            try { await engine.RunAsync(new("upload") { Path = picker.FileName }, assigned: id => uploadId = id); }
            catch (Exception ex) { outcome = ex.Message; }
            finally { uploadId = null; if (!IsDisposed) { upload.Enabled = !engine.ViewOnly; cancel.Enabled = false; await RefreshFiles(); if (!IsDisposed) notice.Text = outcome; } }
        };
        cancel.Click += async (_, _) => { if (uploadId is { } id) await Execute(new("cancelUpload") { Target = id }); };
        mount.Click += async (_, _) =>
        {
            if (files.SelectedItems.Count != 1) return;
            string filename = files.SelectedItems[0].Text;
            if (filename.EndsWith(".incomplete", StringComparison.OrdinalIgnoreCase)) { notice.Text = "Upload the same local file again to resume this incomplete image"; return; }
            await Execute(new("rpc") { Method = "mountWithStorage", Params = JsonSerializer.SerializeToElement(new { filename, mode = mode.SelectedItem!.ToString() }) });
            await RefreshFiles();
        };
        eject.Click += async (_, _) => { await Execute(new("rpc") { Method = "unmountImage" }); await RefreshFiles(); };
        upload.Enabled = mount.Enabled = eject.Enabled = !engine.ViewOnly;
        engine.EventReceived += OnEvent;
        Shown += async (_, _) => await RefreshFiles();
        FormClosed += (_, _) => { engine.EventReceived -= OnEvent; if (uploadId is { } id) _ = Execute(new("cancelUpload") { Target = id }); };
    }
    private async Task<JsonElement?> Execute(EngineCommand command)
    {
        try { var response = await engine.RunAsync(command); return response.TryGetProperty("result", out var result) ? result : response; }
        catch (Exception ex) { if (!IsDisposed) notice.Text = ex.Message; return null; }
    }
    private async Task RefreshFiles()
    {
        var response = await Execute(new("rpc") { Method = "listStorageFiles" });
        if (IsDisposed || response is null) return;
        files.Items.Clear();
        if (response.Value.TryGetProperty("files", out var array)) foreach (var file in array.EnumerateArray())
            files.Items.Add(new ListViewItem([file.GetProperty("filename").GetString() ?? "", file.GetProperty("size").GetInt64().ToString("N0")]));
        var mounted = await Execute(new("rpc") { Method = "getVirtualMediaState" });
        if (IsDisposed || mounted is null) return;
        if (mounted.Value.ValueKind == JsonValueKind.Null) notice.Text = "Nothing mounted. Uploading the same file resumes an incomplete upload.";
        else if (mounted.Value.TryGetProperty("filename", out var filename)) notice.Text = "Mounted: " + filename.GetString();
    }
    private void OnEvent(JsonElement evt)
    {
        if (!evt.TryGetProperty("type", out var type) || type.GetString() != "uploadProgress" || !evt.TryGetProperty("upload", out var value)) return;
        var update = value.Clone();
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() =>
        {
            if (IsDisposed || uploadId != update.GetProperty("id").GetInt64()) return;
            long sent = update.GetProperty("sent").GetInt64(), total = update.GetProperty("total").GetInt64();
            progress.Value = total > 0 ? (int)Math.Clamp((double)sent / total * 1000, 0, 1000) : 0;
            notice.Text = $"Uploaded {sent:N0} / {total:N0} bytes";
        }); } catch (InvalidOperationException) { }
    }
}
