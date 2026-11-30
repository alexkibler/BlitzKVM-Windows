using System.ComponentModel;
using System.Runtime.InteropServices;
using BlitzKvm.Core;

namespace BlitzKvm.App;

internal sealed class KeyboardCapture(EngineProcess engine, Action released) : IDisposable
{
    private delegate nint HookProc(int code, nint message, nint data);
    private HookProc? callback;
    private nint hook;
    private readonly HashSet<byte> held = [];
    private CaptureGesture gesture = new();
    public bool Captured => hook != 0;
    public bool HasHeldKeys => held.Count != 0;
    public event Action? InputActivity;

    public void Capture(ReleaseGesture releaseGesture)
    {
        if (Captured || !engine.Connected || engine.ViewOnly) return;
        gesture = new(releaseGesture); held.Clear();
        callback = OnKey;
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not capture system keys");
    }
    public void CancelGesture() => gesture.Cancel();
    private nint OnKey(int code, nint message, nint data)
    {
        if (code < 0 || !Captured) return CallNextHookEx(hook, code, message, data);
        try
        {
            if (!engine.Connected) { Release(); return CallNextHookEx(0, code, message, data); }
            var key = Marshal.PtrToStructure<LowLevelKey>(data);
            bool down = message == 0x100 || message == 0x104;
            bool up = message == 0x101 || message == 0x105;
            if (!down && !up) return CallNextHookEx(hook, code, message, data);
            InputActivity?.Invoke();
            uint scan = key.ScanCode;
            bool extended = (key.Flags & 1) != 0;
            if (scan == 0)
            {
                uint mapped = MapVirtualKey(key.VirtualKey, 4);
                scan = mapped & 0xff; extended |= (mapped & 0xff00) == 0xe000;
            }
            byte usage = HidKeys.FromScanCode(scan, extended, key.VirtualKey);
            if (usage != 0)
            {
                // USB keyboards represent held state; local autorepeat must not duplicate presses.
                if (down ? held.Add(usage) : held.Remove(usage)) engine.SendInput(Protocol.Key(usage, down));
                if (gesture.Key(usage, down)) Release();
            }
            else if (down) gesture.Cancel();
            return 1;
        }
        catch { Release(); return CallNextHookEx(0, code, message, data); }
    }
    public void Release()
    {
        if (hook != 0) { UnhookWindowsHookEx(hook); hook = 0; }
        held.Clear(); gesture.Reset();
        _ = engine.ReleaseAllAsync();
        released();
    }
    public void Dispose() { Release(); callback = null; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LowLevelKey { public uint VirtualKey, ScanCode, Flags, Time; public nuint Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
