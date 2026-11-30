using BlitzKvm.Core;

namespace BlitzKvm.App;

internal static class Dialogs
{
    public static string? Text(IWin32Window owner, string title, string label, bool password = false)
    {
        using var dialog = new Form { Text = title, Width = 460, Height = 190, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var input = new TextBox { Left = 16, Top = 46, Width = 410, UseSystemPasswordChar = password };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 250, Top = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 340, Top = 90 };
        dialog.Controls.AddRange([new Label { Text = label, Left = 16, Top = 16, Width = 410 }, input, ok, cancel]);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK ? input.Text : null;
    }
    public static Device? EditDevice(IWin32Window owner, Device? existing = null)
    {
        using var dialog = new Form { Text = "Device", Width = 510, Height = 390, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog };
        var name = new TextBox { Left = 16, Top = 40, Width = 460, Text = existing?.Name ?? "JetKVM" };
        var addresses = new TextBox { Left = 16, Top = 105, Width = 460, Height = 120, Multiline = true, ScrollBars = ScrollBars.Vertical, Text = existing is null ? "http://127.0.0.1:8080" : string.Join(Environment.NewLine, existing.Addresses) };
        var gesture = new ComboBox { Left = 16, Top = 260, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
        gesture.DataSource = Enum.GetValues<ReleaseGesture>(); gesture.SelectedItem = existing?.ReleaseGesture ?? ReleaseGesture.ControlAlt;
        var ok = new Button { Text = "Save", Left = 305, Top = 300, Width = 80 };
        var cancel = new Button { Text = "Cancel", Left = 395, Top = 300, Width = 80, DialogResult = DialogResult.Cancel };
        Device? result = null;
        ok.Click += (_, _) =>
        {
            try
            {
                var list = addresses.Lines.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Device.NormalizeAddress).ToArray();
                if (string.IsNullOrWhiteSpace(name.Text) || list.Length == 0) throw new ArgumentException("Enter a name and at least one address");
                result = (existing ?? new Device()) with { Name = name.Text.Trim(), Addresses = list, ReleaseGesture = (ReleaseGesture)gesture.SelectedItem! };
                dialog.DialogResult = DialogResult.OK;
            }
            catch (ArgumentException ex) { MessageBox.Show(dialog, ex.Message, "Device"); }
        };
        dialog.Controls.AddRange([new Label { Text = "Name", Left = 16, Top = 18 }, name, new Label { Text = "Addresses, tried top to bottom (one per line)", Left = 16, Top = 80, Width = 460 }, addresses, new Label { Text = "Release capture: press and release alone", Left = 16, Top = 237, Width = 460 }, gesture, ok, cancel]);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }
}
