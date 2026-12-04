namespace BlitzKvm.Core;

/// <summary>
/// Converts Windows wheel deltas (120 per notch; smaller steps from trackpads and
/// high-resolution wheels) into signed HID wheel steps, applying the user's
/// direction and sensitivity. Fractions carry over so slow scrolling still moves.
/// </summary>
public sealed class ScrollAccumulator
{
    public const int Notch = 120;
    public static readonly double[] Sensitivities = [0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4];
    private double x, y;
    public bool Invert { get; set; }
    public double Sensitivity { get; set => field = Clamp(value); } = 1;

    public static double Clamp(double sensitivity) =>
        double.IsFinite(sensitivity) ? Math.Clamp(sensitivity, Sensitivities[0], Sensitivities[^1]) : 1;

    /// <summary>Adds a wheel delta and returns whole steps to send now (each within sbyte range).</summary>
    public (sbyte X, sbyte Y) Add(int delta, bool horizontal)
    {
        double scaled = delta * Sensitivity / Notch * (Invert ? -1 : 1);
        ref double axis = ref horizontal ? ref x : ref y;
        // A direction change discards the opposite-direction remainder so reversal is immediate.
        if (axis != 0 && Math.Sign(axis) != Math.Sign(scaled)) axis = 0;
        axis += scaled;
        int steps = (int)Math.Clamp(Math.Truncate(axis), -127, 127);
        axis -= steps;
        return horizontal ? ((sbyte)steps, (sbyte)0) : ((sbyte)0, (sbyte)steps);
    }

    public void Reset() => x = y = 0;
}
