using System.Text.Json;
using System.Text.Json.Serialization;
using WaterDrop.Core.Trust;

namespace WaterDrop.Core.Transfer;

/// <summary>
/// Persisted summary and telemetry metrics for a finished transfer session.
/// </summary>
public sealed record TransferHistoryEntry
{
    public required Guid SessionId { get; init; }
    public required TransferDirection Direction { get; init; }
    public required Guid PeerDeviceId { get; init; }
    public required string PeerDeviceName { get; init; }
    public required TransferState State { get; init; }
    public long BytesTransferred { get; init; }
    public long TotalBytes { get; init; }
    public int FilesCompleted { get; init; }
    public int TotalFiles { get; init; }
    public string DestinationFolder { get; init; } = string.Empty;
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset CompletedUtc { get; init; }
    public double DurationSeconds { get; init; }
    public double AverageSpeedBytesPerSecond { get; init; }
    public double PeakSpeedBytesPerSecond { get; init; }
    public double MinSpeedBytesPerSecond { get; init; }
    public IReadOnlyList<double> SpeedSamplesBytesPerSecond { get; init; } = [];
    public string? Message { get; init; }
}

/// <summary>
/// Thread-safe persistent history store backed by %LocalAppData%\WaterDrop\transfers.json.
/// </summary>
public sealed class TransferHistoryStore
{
    private const int MaxEntries = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _filePath;
    private readonly Lock _sync = new();
    private readonly List<TransferHistoryEntry> _entries = [];

    /// <summary>
    /// Initializes the store using %LocalAppData%\WaterDrop\transfers.json.
    /// </summary>
    public TransferHistoryStore()
        : this(GetDefaultFilePath())
    {
    }

    /// <summary>
    /// Initializes the store at a custom file path (intended for unit testing).
    /// </summary>
    public TransferHistoryStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        _filePath = filePath;
        LoadFromDisk();
    }

    /// <summary>
    /// Returns the default transfers.json path.
    /// </summary>
    public static string GetDefaultFilePath() =>
        Path.Combine(LocalDeviceStore.GetDefaultDataDirectory(), "transfers.json");

    /// <summary>
    /// Returns all persisted transfer entries ordered newest-first.
    /// </summary>
    public IReadOnlyList<TransferHistoryEntry> GetAll()
    {
        lock (_sync)
        {
            return [.. _entries];
        }
    }

    /// <summary>
    /// Inserts or updates a transfer history entry and persists to disk.
    /// </summary>
    public void Upsert(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_sync)
        {
            int existingIndex = _entries.FindIndex(e => e.SessionId == entry.SessionId);
            if (existingIndex >= 0)
            {
                _entries[existingIndex] = entry;
            }
            else
            {
                _entries.Insert(0, entry);
            }

            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            }

            SaveToDisk();
        }
    }

    /// <summary>
    /// Removes all persisted transfer history entries.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            SaveToDisk();
        }
    }

    private void LoadFromDisk()
    {
        lock (_sync)
        {
            _entries.Clear();
            if (!File.Exists(_filePath))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                List<TransferHistoryEntry>? loaded = JsonSerializer.Deserialize<List<TransferHistoryEntry>>(json, JsonOptions);
                if (loaded is not null)
                {
                    _entries.AddRange(loaded.Where(e => e.SessionId != Guid.Empty).Take(MaxEntries));
                }
            }
            catch (JsonException)
            {
                // Preserve empty history if file is malformed.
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

        string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(_entries, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
