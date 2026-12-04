namespace BlitzKvm.Core;

public readonly record struct VideoRect(double X, double Y, double Width, double Height)
{
    public static VideoRect Fit(double width, double height, int sourceWidth, int sourceHeight)
    {
        if (width <= 0 || height <= 0 || sourceWidth <= 0 || sourceHeight <= 0) return default;
        double scale = Math.Min(width / sourceWidth, height / sourceHeight);
        double w = sourceWidth * scale, h = sourceHeight * scale;
        return new((width - w) / 2, (height - h) / 2, w, h);
    }
    public bool Contains(double x, double y) => Width > 0 && Height > 0 && x >= X && y >= Y && x < X + Width && y < Y + Height;
    public (int X, int Y)? Absolute(double x, double y)
    {
        if (Width <= 0 || Height <= 0 || !double.IsFinite(x) || !double.IsFinite(y)) return null;
        return ((int)Math.Round(Math.Clamp((x - X) / Math.Max(1, Width - 1), 0, 1) * 32767),
                (int)Math.Round(Math.Clamp((y - Y) / Math.Max(1, Height - 1), 0, 1) * 32767));
    }
}

/// <summary>Physical PC set-1 scan codes, independent of the local language/layout.</summary>
public static class HidKeys
{
    private static readonly byte[] Basic = Build();
    private static byte[] Build()
    {
        var map = new byte[128];
        void Set(int scan, params byte[] values) => values.CopyTo(map, scan);
        Set(1, 0x29, 0x1e, 0x1f, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x2d, 0x2e, 0x2a, 0x2b);
        Set(0x10, 0x14, 0x1a, 0x08, 0x15, 0x17, 0x1c, 0x18, 0x0c, 0x12, 0x13, 0x2f, 0x30, 0x28, 0xe0);
        Set(0x1e, 0x04, 0x16, 0x07, 0x09, 0x0a, 0x0b, 0x0d, 0x0e, 0x0f, 0x33, 0x34, 0x35, 0xe1, 0x31);
        Set(0x2c, 0x1d, 0x1b, 0x06, 0x19, 0x05, 0x11, 0x10, 0x36, 0x37, 0x38, 0xe5, 0x55, 0xe2, 0x2c, 0x39);
        Set(0x3b, 0x3a, 0x3b, 0x3c, 0x3d, 0x3e, 0x3f, 0x40, 0x41, 0x42, 0x43, 0x53, 0x47);
        Set(0x47, 0x5f, 0x60, 0x61, 0x56, 0x5c, 0x5d, 0x5e, 0x57, 0x59, 0x5a, 0x5b, 0x62, 0x63);
        map[0x56] = 0x64; map[0x57] = 0x44; map[0x58] = 0x45;
        for (int i = 0; i < 10; i++) map[0x64 + i] = (byte)(0x68 + i);
        map[0x76] = 0x73;
        return map;
    }
    public static byte FromScanCode(uint scanCode, bool extended, uint virtualKey = 0)
    {
        // Pause has an E1 sequence and PrintScreen has synthetic shift events.
        if (virtualKey == 0x13) return 0x48;
        if (virtualKey == 0x2c) return 0x46;
        byte usage = scanCode == 0 ? (byte)0 : !extended ? (scanCode < Basic.Length ? Basic[scanCode] : (byte)0) : (byte)(scanCode switch
        {
            // The low-level hook flags Right Shift and Num Lock as extended although they are not.
            0x36 => 0xe5, 0x45 => 0x53,
            0x1c => 0x58, 0x1d => 0xe4, 0x35 => 0x54, 0x38 => 0xe6,
            0x47 => 0x4a, 0x48 => 0x52, 0x49 => 0x4b, 0x4b => 0x50,
            0x4d => 0x4f, 0x4f => 0x4d, 0x50 => 0x51, 0x51 => 0x4e,
            0x52 => 0x49, 0x53 => 0x4c, 0x5b => 0xe3, 0x5c => 0xe7, 0x5d => 0x65,
            _ => 0
        });
        if (usage != 0) return usage;
        // No usable scan code (input-injection/accessibility tools, unusual flags): a modifier
        // must still reach the target and be released, so fall back to its virtual key.
        return virtualKey switch
        {
            0x10 or 0xa0 => 0xe1, 0xa1 => 0xe5,
            0x11 or 0xa2 => extended ? (byte)0xe4 : (byte)0xe0, 0xa3 => 0xe4,
            0x12 or 0xa4 => extended ? (byte)0xe6 : (byte)0xe2, 0xa5 => 0xe6,
            0x5b => 0xe3, 0x5c => 0xe7, _ => 0
        };
    }
}

public enum ReleaseGesture { ControlAlt, ControlWindows, AltShift }

public sealed class CaptureGesture(ReleaseGesture gesture = ReleaseGesture.ControlAlt)
{
    private readonly HashSet<byte> held = [];
    private bool armed, dirty;
    private bool First(byte u) => gesture switch { ReleaseGesture.ControlWindows or ReleaseGesture.ControlAlt => u is 0xe0 or 0xe4, _ => u is 0xe2 or 0xe6 };
    private bool Second(byte u) => gesture switch { ReleaseGesture.ControlAlt => u is 0xe2 or 0xe6, ReleaseGesture.ControlWindows => u is 0xe3 or 0xe7, _ => u is 0xe1 or 0xe5 };
    public bool Key(byte usage, bool down)
    {
        if (down)
        {
            held.Add(usage);
            if (!First(usage) && !Second(usage)) dirty = true;
            if (!dirty && held.Any(First) && held.Any(Second)) armed = true;
        }
        else held.Remove(usage);
        if (held.Count != 0) return false;
        bool release = armed && !dirty;
        Reset();
        return release;
    }
    public void Cancel() { if (held.Count > 0) dirty = true; }
    public void Reset() { held.Clear(); armed = dirty = false; }
}
