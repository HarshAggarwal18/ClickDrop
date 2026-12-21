using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClickDrop.Core.Security;

namespace ClickDrop.Core.Trust;

public sealed class TrustedDevice
{
    [JsonPropertyName("pin")] public string Pin { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("port")] public int Port { get; set; }

    /// <summary>Most recent first. Only local-network addresses are ever stored.</summary>
    [JsonPropertyName("addresses")] public List<string> Addresses { get; set; } = new();

    /// <summary>Receive files from this device without asking each time.</summary>
    [JsonPropertyName("autoReceive")] public bool AutoReceive { get; set; }

    /// <summary>Accept copied text, links and images from this device.</summary>
    [JsonPropertyName("clipboard")] public bool Clipboard { get; set; } = true;

    [JsonPropertyName("pairedAt")] public DateTimeOffset PairedAt { get; set; }
    [JsonPropertyName("lastSeen")] public DateTimeOffset? LastSeen { get; set; }

    [JsonIgnore] public string ShortId => Pins.Short(Pin);

    public TrustedDevice Clone() => new()
    {
        Pin = Pin, Name = Name, Kind = Kind, Port = Port, Addresses = new List<string>(Addresses),
        AutoReceive = AutoReceive, Clipboard = Clipboard, PairedAt = PairedAt, LastSeen = LastSeen,
    };
}

/// <summary>The list of paired devices, saved as JSON. Thread-safe; readers get copies.</summary>
public sealed class TrustStore
{
    private readonly string? _path;
    private readonly object _lock = new();
    private readonly List<TrustedDevice> _devices = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public TrustStore(string? path)
    {
        _path = path;
        if (path is not null && File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<List<TrustedDevice>>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null) _devices.AddRange(loaded.Where(d => Pins.IsWellFormed(d.Pin)));
            }
            catch (JsonException)
            {
                // A damaged file means no trusted devices; the user pairs again.
            }
        }
    }

    public event Action? Changed;

    public IReadOnlyList<TrustedDevice> All()
    {
        lock (_lock) return _devices.Select(d => d.Clone()).ToList();
    }

    public TrustedDevice? Find(string pin)
    {
        lock (_lock) return _devices.FirstOrDefault(d => Pins.Equal(d.Pin, pin))?.Clone();
    }

    public TrustedDevice? FindByShortId(string shortId)
    {
        lock (_lock) return _devices.FirstOrDefault(d => d.ShortId == shortId)?.Clone();
    }

    public bool IsTrusted(string pin) => Find(pin) is not null;

    public void Upsert(TrustedDevice device)
    {
        lock (_lock)
        {
            _devices.RemoveAll(d => d.Pin == device.Pin);
            _devices.Add(device.Clone());
            Save();
        }
        Changed?.Invoke();
    }

    public bool Remove(string pin)
    {
        bool removed;
        lock (_lock)
        {
            removed = _devices.RemoveAll(d => d.Pin == pin) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void Update(string pin, Action<TrustedDevice> change, bool notify = true)
    {
        bool found;
        lock (_lock)
        {
            TrustedDevice? d = _devices.FirstOrDefault(x => x.Pin == pin);
            found = d is not null;
            if (d is not null)
            {
                change(d);
                Save();
            }
        }
        if (found && notify) Changed?.Invoke();
    }

    /// <summary>Remembers where a device was last reached.</summary>
    public void RecordAddress(string pin, string address, int port)
    {
        Update(pin, d =>
        {
            d.Addresses.Remove(address);
            d.Addresses.Insert(0, address);
            if (d.Addresses.Count > 4) d.Addresses.RemoveRange(4, d.Addresses.Count - 4);
            if (port > 0) d.Port = port;
            d.LastSeen = DateTimeOffset.UtcNow;
        }, notify: true);
    }

    private void Save()
    {
        if (_path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_devices, JsonOptions));
        File.Move(tmp, _path, overwrite: true);
    }
}
