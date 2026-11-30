namespace BlitzKvm.Core;

/// <summary>A typed password may be saved only for the device and connection that accepted it.</summary>
public sealed class PendingCredential(Guid deviceId, string secret)
{
    public string? ForAuthenticatedConnection(Guid connectedDevice, string? usedPassword, string phase) =>
        phase == "connected" && deviceId == connectedDevice && string.Equals(secret, usedPassword, StringComparison.Ordinal) ? secret : null;
}
