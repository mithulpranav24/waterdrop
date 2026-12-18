using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaterDrop.App.Helpers;
using WaterDrop.App.Services;
using WaterDrop.Core.Discovery;
using WaterDrop.Core.Networking;
using WaterDrop.Core.Transfer;
using WaterDrop.Core.Trust;

namespace WaterDrop.App.ViewModels;

/// <summary>
/// Represents a staged file or folder queued for sending.
/// </summary>
public sealed class StagedItemViewModel
{
    public StagedItemViewModel(string fullPath, bool isDirectory, string sizeDisplay)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(Name))
        {
            Name = fullPath;
        }

        SizeDisplay = sizeDisplay;
        Glyph = isDirectory ? "\uE8B7" : "\uE8A5";
    }

    public string FullPath { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
    public string SizeDisplay { get; }
    public string Glyph { get; }
}

/// <summary>
/// Observable view model representing a discovered peer on the local network.
/// </summary>
public sealed partial class PeerItemViewModel : ObservableObject
{
    public PeerItemViewModel(DiscoveredPeer peer, bool isTrusted)
    {
        Peer = peer;
        IsTrusted = isTrusted;
        DeviceName = peer.DeviceName;
        LinkBadge = peer.LinkBadge;
        EndpointAddress = peer.ActiveLink.Address.ToString();
        LinkGlyph = GetLinkGlyph(peer.ActiveLink.LinkType);
    }

    [ObservableProperty]
    public partial bool IsTrusted { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial string DeviceName { get; set; }

    [ObservableProperty]
    public partial string LinkBadge { get; set; }

    [ObservableProperty]
    public partial string EndpointAddress { get; set; }

    [ObservableProperty]
    public partial string LinkGlyph { get; set; }

    public DiscoveredPeer Peer { get; private set; }
    public Guid DeviceId => Peer.DeviceId;

    public void UpdateFrom(DiscoveredPeer peer, bool isTrusted)
    {
        Peer = peer;
        IsTrusted = isTrusted;
        DeviceName = peer.DeviceName;
        LinkBadge = peer.LinkBadge;
        EndpointAddress = peer.ActiveLink.Address.ToString();
        LinkGlyph = GetLinkGlyph(peer.ActiveLink.LinkType);
    }

    private static string GetLinkGlyph(LinkType linkType) => linkType switch
    {
        LinkType.Ethernet => "\uE839",
        LinkType.Hotspot => "\uE704",
        LinkType.WiFi => "\uE701",
        _ => "\uE968"
    };
}

/// <summary>
/// Observable progress and telemetry card for an active, queued, or completed transfer session.
/// </summary>
public sealed partial class TransferItemViewModel : ObservableObject
{
    private const int MaxSpeedSamples = 60;
    private readonly Action<Guid> _cancelAction;
    private readonly List<double> _speedSamples = [];
    private double _lastSpeedBytesPerSecond;

    public TransferItemViewModel(
        TransferProgress initial,
        string destinationFolder,
        bool preferMbps,
        Action<Guid> cancelAction)
    {
        SessionId = initial.SessionId;
        Direction = initial.Direction;
        PeerDeviceId = initial.PeerDeviceId;
        PeerName = initial.PeerDeviceName;
        DestinationFolder = destinationFolder;
        PreferMbps = preferMbps;
        _cancelAction = cancelAction;
        DirectionLabel = FormatDirectionLabel(initial.Direction, initial.State);
        DirectionGlyph = initial.Direction == TransferDirection.Send ? "\uE724" : "\uE896";
        StartedUtc = initial.StartedUtc ?? DateTimeOffset.UtcNow;
        ApplyUpdate(initial);
    }

    public TransferItemViewModel(
        TransferHistoryEntry entry,
        bool preferMbps,
        Action<Guid> cancelAction)
    {
        SessionId = entry.SessionId;
        Direction = entry.Direction;
        PeerDeviceId = entry.PeerDeviceId;
        PeerName = entry.PeerDeviceName;
        DestinationFolder = entry.DestinationFolder;
        PreferMbps = preferMbps;
        _cancelAction = cancelAction;
        DirectionLabel = FormatDirectionLabel(entry.Direction, entry.State);
        DirectionGlyph = entry.Direction == TransferDirection.Send ? "\uE724" : "\uE896";

        State = entry.State;
        BytesTransferred = entry.BytesTransferred;
        TotalBytes = entry.TotalBytes;
        FilesCompleted = entry.FilesCompleted;
        TotalFiles = entry.TotalFiles;
        ProgressPercentage = entry.TotalBytes > 0
            ? Math.Clamp((double)entry.BytesTransferred / entry.TotalBytes * 100.0, 0.0, 100.0)
            : entry.State == TransferState.Completed ? 100.0 : 0.0;
        BytesSummary =
            $"{ByteSizeFormatter.FormatBytes(entry.BytesTransferred)} / {ByteSizeFormatter.FormatBytes(entry.TotalBytes)} • {entry.FilesCompleted}/{entry.TotalFiles} files";

        StartedUtc = entry.StartedUtc;
        CompletedUtc = entry.CompletedUtc;
        Elapsed = TimeSpan.FromSeconds(entry.DurationSeconds);
        AverageSpeedBytesPerSecond = entry.AverageSpeedBytesPerSecond;
        PeakSpeedBytesPerSecond = entry.PeakSpeedBytesPerSecond;
        MinSpeedBytesPerSecond = entry.MinSpeedBytesPerSecond;
        _lastSpeedBytesPerSecond = entry.AverageSpeedBytesPerSecond;
        _speedSamples.AddRange(entry.SpeedSamplesBytesPerSecond);
        SampleVersion = _speedSamples.Count;

        StatusMessage = entry.Message ?? string.Empty;
        HasStatusMessage = !string.IsNullOrWhiteSpace(StatusMessage);
        StateLabel = FormatStateLabel(entry.State);
        IsActive = false;
        CanOpenFolder = Direction == TransferDirection.Receive && entry.State == TransferState.Completed;
        RefreshFormattedTelemetry(TimeSpan.Zero);
    }

    [ObservableProperty]
    public partial TransferState State { get; set; }

    [ObservableProperty]
    public partial long BytesTransferred { get; set; }

    [ObservableProperty]
    public partial long TotalBytes { get; set; }

    [ObservableProperty]
    public partial int FilesCompleted { get; set; }

    [ObservableProperty]
    public partial int TotalFiles { get; set; }

    [ObservableProperty]
    public partial double ProgressPercentage { get; set; }

    [ObservableProperty]
    public partial string BytesSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SpeedDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string AvgSpeedDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string PeakSpeedDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string MinSpeedDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string EtaDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string StartTimeText { get; set; } = "—";

    [ObservableProperty]
    public partial string EndTimeText { get; set; } = "In progress";

    [ObservableProperty]
    public partial string DurationText { get; set; } = "—";

    [ObservableProperty]
    public partial string CurrentFile { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StateLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasStatusMessage { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool CanOpenFolder { get; set; }

    [ObservableProperty]
    public partial bool PreferMbps { get; set; }

    [ObservableProperty]
    public partial int SampleVersion { get; set; }

    public Guid SessionId { get; }
    public TransferDirection Direction { get; }
    public Guid PeerDeviceId { get; }
    public string PeerName { get; }
    public string DestinationFolder { get; }
    public string DirectionLabel { get; private set; }
    public string DirectionGlyph { get; }
    public DateTimeOffset StartedUtc { get; private set; }
    public DateTimeOffset? CompletedUtc { get; private set; }
    public TimeSpan Elapsed { get; private set; }
    public double AverageSpeedBytesPerSecond { get; private set; }
    public double PeakSpeedBytesPerSecond { get; private set; }
    public double MinSpeedBytesPerSecond { get; private set; }
    public IReadOnlyList<double> SpeedSamples => _speedSamples;
    public bool IsPersisted { get; set; }

    public string HeaderText => $"{DirectionLabel} {PeerName}";

    public void SetSpeedUnitPreference(bool preferMbps)
    {
        if (PreferMbps == preferMbps)
        {
            return;
        }

        PreferMbps = preferMbps;
        RefreshFormattedTelemetry(null);
    }

    public void ApplyUpdate(TransferProgress progress)
    {
        State = progress.State;
        BytesTransferred = progress.BytesTransferred;
        TotalBytes = progress.TotalBytes;
        FilesCompleted = progress.FilesCompleted;
        TotalFiles = progress.TotalFiles;
        ProgressPercentage = progress.ProgressPercentage;
        BytesSummary =
            $"{ByteSizeFormatter.FormatBytes(progress.BytesTransferred)} / {ByteSizeFormatter.FormatBytes(progress.TotalBytes)} • {progress.FilesCompleted}/{progress.TotalFiles} files";
        CurrentFile = progress.CurrentFileRelativePath ?? string.Empty;
        StatusMessage = progress.Message ?? string.Empty;
        HasStatusMessage = !string.IsNullOrWhiteSpace(StatusMessage);
        StateLabel = FormatStateLabel(progress.State);
        DirectionLabel = FormatDirectionLabel(Direction, progress.State);
        OnPropertyChanged(nameof(HeaderText));

        if (progress.StartedUtc is DateTimeOffset started)
        {
            StartedUtc = started;
        }

        Elapsed = progress.Elapsed;
        AverageSpeedBytesPerSecond = progress.AverageSpeedBytesPerSecond;
        PeakSpeedBytesPerSecond = progress.PeakSpeedBytesPerSecond;
        MinSpeedBytesPerSecond = progress.MinSpeedBytesPerSecond;
        _lastSpeedBytesPerSecond = progress.SpeedBytesPerSecond;

        if (progress.State == TransferState.Transferring && progress.SpeedBytesPerSecond > 0)
        {
            RecordSpeedSample(progress.SpeedBytesPerSecond);
        }

        IsActive = progress.State is TransferState.Queued or TransferState.PendingApproval or TransferState.Transferring;
        if (!IsActive && CompletedUtc is null)
        {
            CompletedUtc = DateTimeOffset.UtcNow;
        }

        CanOpenFolder = Direction == TransferDirection.Receive && progress.State == TransferState.Completed;
        RefreshFormattedTelemetry(progress.EstimatedTimeRemaining);
    }

    public TransferHistoryEntry ToHistoryEntry() =>
        new()
        {
            SessionId = SessionId,
            Direction = Direction,
            PeerDeviceId = PeerDeviceId,
            PeerDeviceName = PeerName,
            State = State,
            BytesTransferred = BytesTransferred,
            TotalBytes = TotalBytes,
            FilesCompleted = FilesCompleted,
            TotalFiles = TotalFiles,
            DestinationFolder = DestinationFolder,
            StartedUtc = StartedUtc,
            CompletedUtc = CompletedUtc ?? DateTimeOffset.UtcNow,
            DurationSeconds = Elapsed.TotalSeconds,
            AverageSpeedBytesPerSecond = AverageSpeedBytesPerSecond,
            PeakSpeedBytesPerSecond = PeakSpeedBytesPerSecond,
            MinSpeedBytesPerSecond = MinSpeedBytesPerSecond,
            SpeedSamplesBytesPerSecond = [.. _speedSamples],
            Message = string.IsNullOrWhiteSpace(StatusMessage) ? null : StatusMessage
        };

    private void RecordSpeedSample(double speedBytesPerSecond)
    {
        if (_speedSamples.Count >= MaxSpeedSamples)
        {
            for (int i = 0; i < _speedSamples.Count / 2; i++)
            {
                _speedSamples[i] = (_speedSamples[i * 2] + _speedSamples[(i * 2) + 1]) / 2.0;
            }

            _speedSamples.RemoveRange(_speedSamples.Count / 2, _speedSamples.Count - (_speedSamples.Count / 2));
        }

        _speedSamples.Add(speedBytesPerSecond);
        SampleVersion++;
    }

    private void RefreshFormattedTelemetry(TimeSpan? eta)
    {
        double displayedSpeed = State == TransferState.Completed
            ? AverageSpeedBytesPerSecond
            : _lastSpeedBytesPerSecond;

        SpeedDisplay = ByteSizeFormatter.FormatSpeed(displayedSpeed, PreferMbps);
        AvgSpeedDisplay = ByteSizeFormatter.FormatSpeed(AverageSpeedBytesPerSecond, PreferMbps);
        PeakSpeedDisplay = ByteSizeFormatter.FormatSpeed(PeakSpeedBytesPerSecond, PreferMbps);
        MinSpeedDisplay = ByteSizeFormatter.FormatSpeed(MinSpeedBytesPerSecond, PreferMbps);

        StartTimeText = StartedUtc.LocalDateTime.ToString("MMM d, HH:mm:ss", CultureInfo.CurrentCulture);
        EndTimeText = CompletedUtc is { } ended
            ? ended.LocalDateTime.ToString("MMM d, HH:mm:ss", CultureInfo.CurrentCulture)
            : State is TransferState.Queued or TransferState.PendingApproval
                ? "Waiting"
                : "In progress";
        DurationText = ByteSizeFormatter.FormatDuration(Elapsed);

        if (eta is not null || State != TransferState.Transferring)
        {
            EtaDisplay = ByteSizeFormatter.FormatEta(eta, State);
        }
    }

    private static string FormatDirectionLabel(TransferDirection direction, TransferState state) =>
        (direction, state) switch
        {
            (TransferDirection.Send, TransferState.Completed) => "Sent to",
            (TransferDirection.Receive, TransferState.Completed) => "Received from",
            (TransferDirection.Send, TransferState.Queued or TransferState.PendingApproval or TransferState.Transferring) => "Sending to",
            (TransferDirection.Receive, TransferState.Queued or TransferState.PendingApproval or TransferState.Transferring) => "Receiving from",
            (TransferDirection.Send, _) => "Transfer to",
            (TransferDirection.Receive, _) => "Transfer from",
            _ => "Transfer"
        };

    private static string FormatStateLabel(TransferState state) => state switch
    {
        TransferState.Queued => "Queued",
        TransferState.PendingApproval => "Waiting for approval",
        TransferState.Transferring => "Transferring",
        TransferState.Completed => "Completed",
        TransferState.Declined => "Declined",
        TransferState.Cancelled => "Cancelled",
        TransferState.Failed => "Failed",
        _ => state.ToString()
    };

    [RelayCommand]
    private void Cancel() => _cancelAction(SessionId);

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(DestinationFolder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", DestinationFolder) { UseShellExecute = true });
        }
    }
}

/// <summary>
/// Observable view model for a persisted trusted device row.
/// </summary>
public sealed partial class TrustedDeviceItemViewModel : ObservableObject
{
    private readonly WaterDropCoordinator _coordinator;
    private bool _autoAccept;

    public TrustedDeviceItemViewModel(TrustedDevice device, WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        DeviceId = device.DeviceId;
        DisplayName = device.DisplayName;
        ShortId = device.DeviceId.ToString("N")[..8].ToUpperInvariant();
        AddedText = $"Added {device.AddedUtc.LocalDateTime:g}";
        LastSeenText = $"Last seen {device.LastSeenUtc.LocalDateTime:g}";
        _autoAccept = device.AutoAccept;
    }

    public Guid DeviceId { get; }
    public string DisplayName { get; }
    public string ShortId { get; }
    public string AddedText { get; }

    [ObservableProperty]
    public partial string LastSeenText { get; set; }

    public bool AutoAccept
    {
        get => _autoAccept;
        set
        {
            if (SetProperty(ref _autoAccept, value))
            {
                _coordinator.SetTrustedDeviceAutoAccept(DeviceId, value);
            }
        }
    }

    public void SyncFromStore(TrustedDevice device)
    {
        LastSeenText = $"Last seen {device.LastSeenUtc.LocalDateTime:g}";
        if (_autoAccept != device.AutoAccept)
        {
            _autoAccept = device.AutoAccept;
            OnPropertyChanged(nameof(AutoAccept));
        }
    }

    [RelayCommand]
    private void Remove() => _coordinator.RemoveTrustedDevice(DeviceId);
}

/// <summary>
/// Display model for local ranked network adapters in Settings diagnostics.
/// </summary>
public sealed class AdapterInfoViewModel
{
    public AdapterInfoViewModel(NetworkAdapterInfo info)
    {
        Name = info.Name;
        Description = info.Description;
        Badge = info.FormatBadge();
        IpAddress = info.IPv4Address.ToString();
        BroadcastAddress = info.BroadcastAddress.ToString();
        Notes = info.IsApipa
            ? "Direct Cable (APIPA)"
            : info.IsSoftAp
                ? "Windows Mobile Hotspot"
                : "LAN / Subnet";
    }

    public string Name { get; }
    public string Description { get; }
    public string Badge { get; }
    public string IpAddress { get; }
    public string BroadcastAddress { get; }
    public string Notes { get; }
}
