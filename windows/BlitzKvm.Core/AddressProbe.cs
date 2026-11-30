using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace BlitzKvm.Core;

/// <summary>Credential-free reachability only. The engine remains the authority before login/input.</summary>
public static class AddressProbe
{
    public static async Task<string?> FirstAsync(IEnumerable<string> addresses, string? deviceId, string? certificatePin, CancellationToken token = default)
    {
        foreach (string address in addresses)
        {
            if (await AnswersAsync(address, deviceId, certificatePin, token)) return address;
        }
        return null;
    }
    public static async Task<bool> AnswersAsync(string address, string? deviceId, string? certificatePin, CancellationToken token = default)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        handler.ServerCertificateCustomValidationCallback = (_, leaf, chain, errors) =>
            CertificatePinPolicy.Accepts(leaf, chain?.ChainElements.Select(e => e.Certificate).ToArray() ?? [], certificatePin, errors);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1.5) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(1.5));
        var requestToken = timeout.Token;
        try
        {
            using var response = await http.GetAsync(Device.NormalizeAddress(address) + "/device", HttpCompletionOption.ResponseHeadersRead, requestToken);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 65536) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(requestToken);
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int size;
            while ((size = await stream.ReadAsync(buffer, requestToken)) > 0)
            { if (limited.Length + size > 65536) return false; limited.Write(buffer, 0, size); }
            using var json = JsonDocument.Parse(limited.ToArray());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("authMode", out var auth) || auth.ValueKind != JsonValueKind.String) return false;
            if (string.IsNullOrEmpty(deviceId) || !root.TryGetProperty("deviceId", out var id) || id.ValueKind == JsonValueKind.Null) return true;
            return id.ValueKind == JsonValueKind.String && (string.IsNullOrEmpty(id.GetString()) || id.GetString() == deviceId);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { if (token.IsCancellationRequested) token.ThrowIfCancellationRequested(); return false; }
    }
}

public static class CertificatePinPolicy
{
    public static string Fingerprint(X509Certificate2 certificate) => Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));
    public static bool Accepts(X509Certificate2? leaf, IReadOnlyList<X509Certificate2> suppliedChain, string? pin, SslPolicyErrors errors)
    {
        if (leaf is null || (errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
        pin = pin?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(pin)) return true; // Probe sends no credentials and never learns/persists trust.
        if (pin == "webpki") return errors == SslPolicyErrors.None;
        if (Fingerprint(leaf) == pin) return true; // Pinned leaf; TLS already proved possession of its private key.
        var anchor = suppliedChain.FirstOrDefault(c => Fingerprint(c) == pin);
        if (anchor is null) return false;
        using var verified = new X509Chain();
        verified.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        verified.ChainPolicy.CustomTrustStore.Add(anchor);
        verified.ChainPolicy.ExtraStore.AddRange(suppliedChain.ToArray());
        verified.ChainPolicy.DisableCertificateDownloads = true;
        verified.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        // Match upstream tlspin's signed device-CA pins, independent of alias and certificate dates.
        verified.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        return verified.Build(leaf);
    }
}
