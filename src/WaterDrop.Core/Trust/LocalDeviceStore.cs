using System.Text.Json;

namespace WaterDrop.Core.Trust;

/// <summary>
/// Loads and atomically persists the local WaterDrop device identity in device.json.
/// </summary>
public sealed class LocalDeviceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _filePath;
    private readonly Lock _sync = new();

    /// <summary>
    /// Initializes a store using the default %LocalAppData%\WaterDrop\device.json path.
    /// </summary>
    public LocalDeviceStore()
        : this(GetDefaultFilePath())
    {
    }

    /// <summary>
    /// Initializes a store at a specific file path (intended for testing or custom data directories).
    /// </summary>
    public LocalDeviceStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        _filePath = filePath;
    }

    /// <summary>
    /// Gets the backing JSON file path.
    /// </summary>
    public string FilePath => _filePath;

    /// <summary>
    /// Returns the default WaterDrop configuration directory path.
    /// </summary>
    public static string GetDefaultDataDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WaterDrop");

    /// <summary>
    /// Returns the default device.json path.
    /// </summary>
    public static string GetDefaultFilePath() =>
        Path.Combine(GetDefaultDataDirectory(), "device.json");

    /// <summary>
    /// Returns the default folder for saving received files.
    /// </summary>
    public static string GetDefaultDownloadsFolder()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(userProfile, "Downloads", "WaterDrop");
        return downloads;
    }

    /// <summary>
    /// Loads the persisted device identity or creates and saves a new default identity.
    /// </summary>
    public LocalDeviceIdentity LoadOrCreate()
    {
        lock (_sync)
        {
            if (File.Exists(_filePath))
            {
                try
                {
                    string json = File.ReadAllText(_filePath);
                    LocalDeviceIdentity? loaded = JsonSerializer.Deserialize<LocalDeviceIdentity>(json, JsonOptions);
                    if (loaded is not null &&
                        loaded.DeviceId != Guid.Empty &&
                        !string.IsNullOrWhiteSpace(loaded.DeviceName))
                    {
                        LocalDeviceIdentity normalized = loaded with
                        {
                            DefaultSaveFolder = string.IsNullOrWhiteSpace(loaded.DefaultSaveFolder)
                                ? GetDefaultDownloadsFolder()
                                : loaded.DefaultSaveFolder,
                            TransferPort = loaded.TransferPort == 0
                                ? WaterDropProtocol.DefaultTransferPort
                                : loaded.TransferPort,
                            DiscoveryPort = loaded.DiscoveryPort == 0
                                ? WaterDropProtocol.DefaultDiscoveryPort
                                : loaded.DiscoveryPort
                        };

                        if (!normalized.Equals(loaded))
                        {
                            SaveInternal(normalized);
                        }

                        return normalized;
                    }
                }
                catch (JsonException)
                {
                    // Fall through and regenerate a valid identity file if corrupted.
                }
            }

            LocalDeviceIdentity created = new()
            {
                DeviceId = Guid.NewGuid(),
                DeviceName = Environment.MachineName,
                DefaultSaveFolder = GetDefaultDownloadsFolder(),
                TransferPort = WaterDropProtocol.DefaultTransferPort,
                DiscoveryPort = WaterDropProtocol.DefaultDiscoveryPort
            };

            SaveInternal(created);
            return created;
        }
    }

    /// <summary>
    /// Atomically persists an updated device identity.
    /// </summary>
    public void Save(LocalDeviceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.DeviceId == Guid.Empty)
        {
            throw new ArgumentException("DeviceId must be non-empty.", nameof(identity));
        }

        if (string.IsNullOrWhiteSpace(identity.DeviceName))
        {
            throw new ArgumentException("DeviceName cannot be empty.", nameof(identity));
        }

        lock (_sync)
        {
            SaveInternal(identity);
        }
    }

    private void SaveInternal(LocalDeviceIdentity identity)
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(identity, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
