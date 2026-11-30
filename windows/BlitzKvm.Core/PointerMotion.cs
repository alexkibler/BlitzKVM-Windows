namespace BlitzKvm.Core;

/// <summary>UI-thread motion slot. Button transitions flush the last drag position first.</summary>
public sealed class PointerMotion(Action<int, int, byte> send)
{
    private (int X, int Y, byte Buttons)? pending;
    public long Coalesced { get; private set; }
    public void Move(int x, int y, byte buttons)
    {
        if (pending is not null) Coalesced++;
        pending = (x, y, buttons);
    }
    public void Transition(int x, int y, byte buttons)
    {
        Flush();
        send(x, y, buttons);
    }
    public void Flush()
    {
        var move = pending; pending = null;
        if (move is { } p) send(p.X, p.Y, p.Buttons);
    }
    public void Reset() => pending = null;
}
