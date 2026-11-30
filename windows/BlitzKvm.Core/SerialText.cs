using System.Text;

namespace BlitzKvm.Core;

/// <summary>Plain-text serial output, with bounded ANSI sequences across chunk boundaries.</summary>
public sealed class SerialText
{
    private enum Mode { Text, Escape, Csi, Osc, OscEscape, Intermediate }
    private Mode mode;
    private int pending;
    private bool afterCr;
    public string Feed(string chunk)
    {
        var output = new StringBuilder(chunk.Length);
        foreach (char c in chunk)
        {
            if (mode != Mode.Text)
            {
                if (++pending > 256 || c is '\r' or '\n' or '\u0018' or '\u001a') { mode = Mode.Text; pending = 0; }
                else
                {
                    switch (mode)
                    {
                        case Mode.Escape:
                            mode = c switch { '[' => Mode.Csi, ']' => Mode.Osc, >= ' ' and <= '/' => Mode.Intermediate, _ => Mode.Text }; break;
                        case Mode.Csi: if (c is >= '@' and <= '~') mode = Mode.Text; else if (c == '\u001b') mode = Mode.Escape; break;
                        case Mode.Osc: if (c == '\a') mode = Mode.Text; else if (c == '\u001b') mode = Mode.OscEscape; break;
                        case Mode.OscEscape: mode = c == '\\' ? Mode.Text : Mode.Escape; break;
                        case Mode.Intermediate: if (c is < ' ' or > '/') mode = Mode.Text; break;
                    }
                    continue;
                }
            }
            if (c == '\u001b') { mode = Mode.Escape; pending = 0; continue; }
            if (c == '\r') { afterCr = true; continue; }
            if (c == '\n') { output.Append('\n'); afterCr = false; continue; }
            if (c != '\t' && (c < ' ' || c == '\u007f')) continue;
            if (afterCr) { output.Append('\n'); afterCr = false; }
            output.Append(c);
        }
        return output.ToString();
    }
}
