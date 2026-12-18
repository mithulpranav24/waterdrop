using System.Text.Json;

namespace WaterDrop.Core.Trust;

/// <summary>
/// Thread-safe persistent store for trusted WaterDrop peer devices.
/// </summary>
public sealed class TrustedDeviceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _filePath;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, TrustedDevice> _devices = [];

    /// <summary>
    /// Initializes the store using %LocalAppData%\WaterDrop\trusted-devices.json.
    /// </summary>
    public TrustedDeviceStore()
        : this(GetDefaultFilePath(), TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes the store with a custom file path and optional time provider.
    /// </summary>
    public TrustedDeviceStore(string filePath, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        _filePath = filePath;
        _timeProvider = timeProvider ?? TimeProvider.System;
        LoadFromDisk();
    }

    /// <summary>
    /// Gets the backing JSON file path.
    /// </summary>
    public string FilePath => _filePath;

    /// <summary>
    /// Returns the default trusted-devices.json file path.
    /// </summary>
    public static string GetDefaultFilePath() =>
        Path.Combine(LocalDeviceStore.GetDefaultDataDirectory(), "trusted-devices.json");

    /// <summary>
    /// Returns all trusted devices ordered by display name.
    /// </summary>
    public IReadOnlyList<TrustedDevice> GetAll()
    {
        lock (_sync)
        {
            List<TrustedDevice> list = [.. _devices.Values];
            list.Sort((left, right) => string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase));
            return list;
        }
    }

    /// <summary>
    /// Attempts to retrieve a trusted device by its identifier.
    /// </summary>
    public TrustedDevice? GetOrDefault(Guid deviceId)
    {
        lock (_sync)
        {
            return _devices.GetValueOrDefault(deviceId);
        }
    }

    /// <summary>
    /// Returns true if the specified device is in the trust store.
    /// </summary>
    public bool IsTrusted(Guid deviceId)
    {
        lock (_sync)
        {
            return _devices.ContainsKey(deviceId);
        }
    }

    /// <summary>
    /// Returns true if the device is trusted and configured for automatic acceptance.
    /// </summary>
    public bool ShouldAutoAccept(Guid deviceId)
    {
        lock (_sync)
        {
            return _devices.TryGetValue(deviceId, out TrustedDevice? device) && device.AutoAccept;
        }
    }

    /// <summary>
    /// Adds a new trusted device or updates an existing entry and persists to disk.
    /// </summary>
    public TrustedDevice TrustDevice(Guid deviceId, string displayName, bool autoAccept = false)
    {
        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("DeviceId must be non-empty.", nameof(deviceId));
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ArgumentException("DisplayName cannot be empty.", nameof(displayName));
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string trimmedName = displayName.Trim();

        lock (_sync)
        {
            TrustedDevice updated = _devices.TryGetValue(deviceId, out TrustedDevice? existing)
                ? existing with
                {
                    DisplayName = trimmedName,
                    LastSeenUtc = now,
                    AutoAccept = autoAccept
                }
                : new TrustedDevice
                {
                    DeviceId = deviceId,
                    DisplayName = trimmedName,
                    AddedUtc = now,
                    LastSeenUtc = now,
                    AutoAccept = autoAccept
                };

            _devices[deviceId] = updated;
            SaveToDisk();
            return updated;
        }
    }

    /// <summary>
    /// Updates the <see cref="TrustedDevice.AutoAccept"/> flag for an existing trusted device.
    /// </summary>
    public bool SetAutoAccept(Guid deviceId, bool autoAccept)
    {
        lock (_sync)
        {
            if (!_devices.TryGetValue(deviceId, out TrustedDevice? existing))
            {
                return false;
            }

            if (existing.AutoAccept == autoAccept)
            {
                return true;
            }

            _devices[deviceId] = existing with { AutoAccept = autoAccept };
            SaveToDisk();
            return true;
        }
    }

    /// <summary>
    /// Updates the last-seen timestamp (and optionally display name) if the device is trusted.
    /// </summary>
    public bool TouchLastSeen(Guid deviceId, string? displayName = null)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_sync)
        {
            if (!_devices.TryGetValue(deviceId, out TrustedDevice? existing))
            {
                return false;
            }

            string resolvedName = string.IsNullOrWhiteSpace(displayName)
                ? existing.DisplayName
                : displayName.Trim();

            _devices[deviceId] = existing with
            {
                DisplayName = resolvedName,
                LastSeenUtc = now
            };

            SaveToDisk();
            return true;
        }
    }

    /// <summary>
    /// Removes a device from the trust store.
    /// </summary>
    public bool Remove(Guid deviceId)
    {
        lock (_sync)
        {
            if (!_devices.Remove(deviceId))
            {
                return false;
            }

            SaveToDisk();
            return true;
        }
    }

    private void LoadFromDisk()
    {
        lock (_sync)
        {
            _devices.Clear();
            if (!File.Exists(_filePath))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                List<TrustedDevice>? items = JsonSerializer.Deserialize<List<TrustedDevice>>(json, JsonOptions);
                if (items is null)
                {
                    return;
                }

                foreach (TrustedDevice item in items)
                {
                    if (item.DeviceId != Guid.Empty && !string.IsNullOrWhiteSpace(item.DisplayName))
                    {
                        _devices[item.DeviceId] = item;
                    }
                }
            }
            catch (JsonException)
            {
                // Preserve clean empty state if the file is malformed.
            }
        }
    }

    private void SaveToDisk()
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        List<TrustedDevice> snapshot = [.. _devices.Values];
        string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
