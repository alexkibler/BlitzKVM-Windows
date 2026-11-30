using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class RoamingTests
{
    [Fact] public void RoamingHonorsOrderIdlePeriodsAndFatalStates()
    {
        string[] addresses = ["http://lan", "http://tailnet"];
        var roaming = new AddressRoaming();
        Assert.True(roaming.Due(addresses, addresses[1], "connected", 0));
        Assert.Equal(RoamingAction.Stay, roaming.Decide(addresses, addresses[1], "connected", addresses[0], false, 0).Action);
        Assert.False(roaming.Due(addresses, addresses[1], "connected", 14999));
        Assert.Equal(RoamingAction.Move, roaming.Decide(addresses, addresses[1], "connected", addresses[0], true, 15000).Action);
        Assert.Equal(RoamingAction.Stay, roaming.Decide(addresses, addresses[0], "fatal_error", addresses[1], true, 18000).Action);
        Assert.Equal(RoamingAction.Reconnect, roaming.Decide(addresses, addresses[0], "disconnected", addresses[0], true, 20000).Action);
    }
    [Fact] public void FailedReachableAddressesDoNotBounceTheSessionAndNetworkChangeRetriesThem()
    {
        string[] addresses = ["http://lan", "http://tailnet"];
        var roaming = new AddressRoaming(); roaming.Failed(addresses[0], 0);
        Assert.Equal(addresses[1], roaming.Order(addresses, 100).First());
        Assert.False(roaming.Due(addresses, addresses[1], "connected", 100));
        roaming.NetworkChanged(1000); Assert.False(roaming.Due(addresses, addresses[1], "connected", 1499));
        Assert.True(roaming.Due(addresses, addresses[1], "connected", 1500));
    }
    [Fact] public void HttpSuccessWithoutAWorkingSessionEventuallyGoesLast()
    {
        string[] addresses = ["http://lan", "http://tailnet"]; var roaming = new AddressRoaming();
        Assert.Equal(RoamingAction.Reconnect, roaming.Decide(addresses, addresses[0], "disconnected", addresses[0], true, 0).Action);
        Assert.Equal(RoamingAction.Stay, roaming.Decide(addresses, addresses[0], "disconnected", addresses[0], true, 1000).Action);
        Assert.Equal(RoamingAction.Stay, roaming.Decide(addresses, addresses[0], "disconnected", addresses[0], true, 20000).Action);
        Assert.Equal(addresses[1], roaming.Order(addresses, 20000).First());
    }
    private static X509Certificate2 Root(RSA key)
    {
        var request = new CertificateRequest("CN=Device Test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(2));
    }
    private static X509Certificate2 Leaf(RSA key, X509Certificate2 root)
    {
        var request = new CertificateRequest("CN=device.example", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.Create(root, DateTimeOffset.UtcNow.AddMinutes(-30), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
    }
    [Fact] public void PublicPinnedCaCannotBeAppendedToAnAttackersCertificateChain()
    {
        using var key = RSA.Create(2048); using var leafKey = RSA.Create(2048); using var attackerKey = RSA.Create(2048);
        using var root = Root(key); using var impostor = Root(attackerKey);
        using var legitimate = Leaf(leafKey, root); using var attacker = Leaf(leafKey, impostor);
        string pin = CertificatePinPolicy.Fingerprint(root);
        Assert.True(CertificatePinPolicy.Accepts(legitimate, [legitimate, root], pin, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(CertificatePinPolicy.Accepts(attacker, [attacker, impostor, root], pin, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(CertificatePinPolicy.Accepts(attacker, [attacker, impostor], pin, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(CertificatePinPolicy.Accepts(attacker, [attacker, impostor], "webpki", SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(CertificatePinPolicy.Accepts(legitimate, [legitimate, root], CertificatePinPolicy.Fingerprint(legitimate), SslPolicyErrors.RemoteCertificateNameMismatch));
    }
}
