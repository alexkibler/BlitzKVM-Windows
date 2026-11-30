using System.Text.Json;

namespace BlitzKvm.Core;

public sealed record Device
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "JetKVM";
    public string[] Addresses { get; init; } = [];
    public string? DeviceID { get; init; }
    public string? CertSHA256 { get; init; }
    public ReleaseGesture ReleaseGesture { get; init; }
    public bool AutoQuality { get; init; } = true;
    public string? QualityLevel { get; init; }
    public static string NormalizeAddress(string value)
    {
        value = value.Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Use an HTTP(S) device hostname/IP with optional port; no password, path or query");
        return uri.GetLeftPart(UriPartial.Authority);
    }
}

public sealed class DeviceStore(string path)
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlitzKvm", "devices.json");
    public async Task<List<Device>> LoadAsync(CancellationToken token = default)
    {
        if (!File.Exists(path)) return [];
        await using var file = File.OpenRead(path);
        var devices = await JsonSerializer.DeserializeAsync<List<Device>>(file, Protocol.Json, token) ?? throw new InvalidDataException("Device store is null");
        Validate(devices);
        return devices;
    }
    public async Task SaveAsync(IReadOnlyList<Device> devices, CancellationToken token = default)
    {
        Validate(devices);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await JsonSerializer.SerializeAsync(file, devices, Protocol.Json, token); await file.FlushAsync(token); file.Flush(true); }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private static void Validate(IReadOnlyList<Device> devices)
    {
        if (devices.Select(d => d.Id).Distinct().Count() != devices.Count) throw new InvalidDataException("Duplicate device identifiers");
        foreach (var d in devices)
        {
            if (d.Id == Guid.Empty || string.IsNullOrWhiteSpace(d.Name) || d.Addresses.Length == 0) throw new InvalidDataException("Device needs a name and addresses");
            foreach (var a in d.Addresses) _ = Device.NormalizeAddress(a);
        }
    }
}
