using System.Text.Json;

namespace FreightDesk.Manager.Mac.Scales;

/// <summary>A serial device macOS shows, e.g. <c>/dev/cu.usbserial-A10K</c>.</summary>
internal sealed record SerialDevice(string Path, string? VendorId, string? ProductId, string? SerialNumber, string? Name)
{
    /// <summary>Identifies the device wherever it is plugged in.</summary>
    public string Key => VendorId is null ? Path : $"usb:{VendorId}:{ProductId}:{SerialNumber}".ToLowerInvariant();
}

internal sealed record PortRecord(string Com, string Key, string Path, string? Name);

/// <summary>
/// FDO only accepts and saves <c>COM&lt;number&gt;</c> as a scale port, and a Mac has none. Each device is given a COM
/// number that stays with it, kept in a small file the window also reads.
/// </summary>
internal sealed class PortRegistry
{
    private const int First = 3;
    private const int Last = 999; // FDO: COM plus one to three digits
    private readonly string _file;
    private readonly Lock _gate = new();
    private readonly List<PortRecord> _records;

    public PortRegistry(string file)
    {
        _file = file;
        _records = Read(file);
    }

    /// <summary>Known devices; an unreadable file counts as empty.</summary>
    public static List<PortRecord> Read(string file)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<PortRecord>>(File.ReadAllText(file)) ?? [])
                .Where(r => r is { Com: not null, Key: not null, Path: not null }).DistinctBy(r => r.Com).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public string? PathOf(string com)
    {
        lock (_gate) return _records.Find(r => r.Com == com)?.Path;
    }

    public IReadOnlyList<(string Com, SerialDevice Device)> Assign(IReadOnlyList<SerialDevice> devices)
    {
        lock (_gate)
        {
            var before = _records.ToList();
            var taken = new HashSet<string>();
            var result = new Dictionary<SerialDevice, string>();
            // Same device in the same socket first, so two identical scales keep their own numbers.
            foreach (var d in devices)
                if (_records.Find(r => r.Key == d.Key && r.Path == d.Path && !taken.Contains(r.Com)) is { } r) Claim(d, r.Com);
            foreach (var d in devices.Where(d => !result.ContainsKey(d)))
            {
                var com = _records.Find(r => r.Key == d.Key && !taken.Contains(r.Com))?.Com ?? NextFree(taken);
                if (com is not null) Claim(d, com);
            }
            if (!before.SequenceEqual(_records)) Save();
            return devices.Where(result.ContainsKey).Select(d => (result[d], d)).ToList();

            void Claim(SerialDevice d, string com)
            {
                taken.Add(com);
                result[d] = com;
                var record = new PortRecord(com, d.Key, d.Path, d.Name);
                var at = _records.FindIndex(r => r.Com == com);
                if (at < 0) _records.Add(record);
                else _records[at] = record;
            }
        }
    }

    private string? NextFree(HashSet<string> taken)
    {
        for (var n = First; n <= Last; n++)
            if (!taken.Contains($"COM{n}") && !_records.Exists(r => r.Com == $"COM{n}")) return $"COM{n}";
        return null;
    }

    private void Save()
    {
        try
        {
            var partial = _file + ".new";
            File.WriteAllText(partial, JsonSerializer.Serialize(_records));
            File.Move(partial, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The numbers still hold until the next start.
        }
    }
}
