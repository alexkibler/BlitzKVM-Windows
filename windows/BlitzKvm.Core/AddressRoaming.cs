namespace BlitzKvm.Core;

public enum RoamingAction { Stay, Reconnect, Move }
public sealed record RoamingDecision(RoamingAction Action, string? Address = null);

/// <summary>Pure monotonic-clock policy; probing never opens a WebRTC session.</summary>
public sealed class AddressRoaming
{
    private readonly Dictionary<string, long> skippedUntil = new(StringComparer.OrdinalIgnoreCase);
    private long nextProbe;
    private string? answeringAddress;
    private long answeringSince;
    public static bool Paused(string phase) => phase is "auth_failed" or "fatal_error" or "other_session" or "rebooting" or "idle";
    public IReadOnlyList<string> Order(IEnumerable<string> addresses, long now) => addresses.OrderBy(a => skippedUntil.GetValueOrDefault(a) > now).ToArray();
    public bool Due(IReadOnlyList<string> addresses, string? current, string phase, long now)
    {
        if (Paused(phase) || addresses.Count == 0 || now < nextProbe) return false;
        return phase != "connected" || Order(addresses, now).FirstOrDefault() != current;
    }
    public void NetworkChanged(long now) { skippedUntil.Clear(); answeringAddress = null; nextProbe = now + 500; }
    public void Failed(string address, long now) { skippedUntil[address] = now + 1_800_000; nextProbe = now; }
    public RoamingDecision Decide(IReadOnlyList<string> addresses, string? current, string phase, string? answered, bool idle, long now)
    {
        nextProbe = now + (phase == "connected" ? 15000 : 3000);
        if (Paused(phase) || answered is null || !addresses.Contains(answered)) { answeringAddress = null; return new(RoamingAction.Stay); }
        if (phase == "connected")
        {
            answeringAddress = null;
            var order = Order(addresses, now).ToList();
            int prior = current is null ? int.MaxValue : order.IndexOf(current);
            if (prior < 0) prior = int.MaxValue;
            return idle && order.IndexOf(answered) < prior ? new(RoamingAction.Move, answered) : new(RoamingAction.Stay);
        }
        if (answered == current)
        {
            bool newlyAnswered = answeringAddress != current;
            if (newlyAnswered) { answeringAddress = current; answeringSince = now; }
            if (now - answeringSince >= 20000 && addresses.Count > 1) { Failed(current, now); answeringAddress = null; return new(RoamingAction.Stay); }
            return newlyAnswered && phase == "disconnected" ? new(RoamingAction.Reconnect, answered) : new(RoamingAction.Stay);
        }
        answeringAddress = null;
        return new(RoamingAction.Move, answered);
    }
}
