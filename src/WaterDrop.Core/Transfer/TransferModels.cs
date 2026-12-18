namespace WaterDrop.Core.Transfer;

/// <summary>
/// Direction of a file transfer session relative to the local device.
/// </summary>
public enum TransferDirection
{
    /// <summary>
    /// Outgoing transfer to a remote peer.
    /// </summary>
    Send,

    /// <summary>
    /// Incoming transfer from a remote peer.
    /// </summary>
    Receive
}

/// <summary>
/// Lifecycle states of a WaterDrop transfer session.
/// </summary>
public enum TransferState
{
    /// <summary>
    /// Waiting in the local outgoing queue behind an active transfer.
    /// </summary>
    Queued,

    /// <summary>
    /// Waiting for remote or local user approval.
    /// </summary>
    PendingApproval,

    /// <summary>
    /// Actively streaming directories and file payloads.
    /// </summary>
    Transferring,

    /// <summary>
    /// All items transferred and checksum-verified.
    /// </summary>
    Completed,

    /// <summary>
    /// Transfer offer was declined by the receiver.
    /// </summary>
    Declined,

    /// <summary>
    /// Transfer was cancelled mid-stream.
    /// </summary>
    Cancelled,

    /// <summary>
    /// Transfer failed due to I/O, network, path validation, or checksum error.
    /// </summary>
    Failed
}

/// <summary>
/// Action taken when a destination file already exists.
/// </summary>
public enum FileConflictPolicy
{
    /// <summary>
    /// Append " (1)", " (2)", etc. before the file extension.
    /// </summary>
    Rename,

    /// <summary>
    /// Replace the existing destination file.
    /// </summary>
    Overwrite,

    /// <summary>
    /// Keep the existing file and discard the newly received copy.
    /// </summary>
    Skip
}

/// <summary>
/// Summary offer sent at the start of a TCP transfer session.
/// </summary>
public sealed record TransferOffer(
    Guid SessionId,
    Guid SenderDeviceId,
    string SenderDeviceName,
    int TotalFiles,
    int TotalDirectories,
    long TotalBytes,
    IReadOnlyList<string> PreviewNames);

/// <summary>
/// Receiver authorization decision for an incoming transfer offer.
/// </summary>
public sealed record TransferDecision
{
    /// <summary>
    /// Whether the receiver accepted the transfer.
    /// </summary>
    public required bool Accepted { get; init; }

    /// <summary>
    /// Destination directory where accepted items should be written.
    /// </summary>
    public string DestinationDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Conflict handling policy for existing destination files.
    /// </summary>
    public FileConflictPolicy ConflictPolicy { get; init; } = FileConflictPolicy.Rename;

    /// <summary>
    /// Optional rejection reason sent back to the sender when declined.
    /// </summary>
    public string? DeclineReason { get; init; }

    /// <summary>
    /// Creates an accepted decision targeting the specified directory.
    /// </summary>
    public static TransferDecision Accept(
        string destinationDirectory,
        FileConflictPolicy conflictPolicy = FileConflictPolicy.Rename) =>
        new()
        {
            Accepted = true,
            DestinationDirectory = destinationDirectory,
            ConflictPolicy = conflictPolicy
        };

    /// <summary>
    /// Creates a declined decision with an optional reason.
    /// </summary>
    public static TransferDecision Decline(string? reason = "Transfer declined by recipient.") =>
        new()
        {
            Accepted = false,
            DeclineReason = reason
        };
}

/// <summary>
/// Directory entry included in a transfer manifest (preserves empty directories).
/// </summary>
public sealed record TransferManifestDirectory(string RelativePath);

/// <summary>
/// File entry included in a transfer manifest.
/// </summary>
public sealed record TransferManifestFile(
    string SourcePath,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteTimeUtc);

/// <summary>
/// Complete outgoing batch built from selected files and folders.
/// </summary>
public sealed record TransferBatch(
    IReadOnlyList<TransferManifestDirectory> Directories,
    IReadOnlyList<TransferManifestFile> Files,
    IReadOnlyList<string> PreviewNames,
    long TotalBytes);

/// <summary>
/// Progress snapshot emitted during send or receive operations.
/// </summary>
public sealed record TransferProgress
{
    /// <summary>
    /// Unique identifier for the transfer session.
    /// </summary>
    public required Guid SessionId { get; init; }

    /// <summary>
    /// Whether this side is sending or receiving.
    /// </summary>
    public required TransferDirection Direction { get; init; }

    /// <summary>
    /// Remote peer device identifier.
    /// </summary>
    public required Guid PeerDeviceId { get; init; }

    /// <summary>
    /// Remote peer display name.
    /// </summary>
    public required string PeerDeviceName { get; init; }

    /// <summary>
    /// Current lifecycle state of the session.
    /// </summary>
    public required TransferState State { get; init; }

    /// <summary>
    /// Total payload bytes transferred so far.
    /// </summary>
    public long BytesTransferred { get; init; }

    /// <summary>
    /// Total payload bytes expected across all files.
    /// </summary>
    public long TotalBytes { get; init; }

    /// <summary>
    /// Number of files fully transferred and verified so far.
    /// </summary>
    public int FilesCompleted { get; init; }

    /// <summary>
    /// Total number of files in the session.
    /// </summary>
    public int TotalFiles { get; init; }

    /// <summary>
    /// Normalized relative path of the file currently being transferred.
    /// </summary>
    public string? CurrentFileRelativePath { get; init; }

    /// <summary>
    /// Current instantaneous transfer throughput in bytes per second.
    /// </summary>
    public double SpeedBytesPerSecond { get; init; }

    /// <summary>
    /// Average transfer throughput across the session in bytes per second.
    /// </summary>
    public double AverageSpeedBytesPerSecond { get; init; }

    /// <summary>
    /// Peak observed transfer throughput in bytes per second.
    /// </summary>
    public double PeakSpeedBytesPerSecond { get; init; }

    /// <summary>
    /// Minimum non-zero observed transfer throughput in bytes per second.
    /// </summary>
    public double MinSpeedBytesPerSecond { get; init; }

    /// <summary>
    /// UTC timestamp when the active transfer phase began.
    /// </summary>
    public DateTimeOffset? StartedUtc { get; init; }

    /// <summary>
    /// Elapsed active transfer duration.
    /// </summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>
    /// Estimated remaining duration, if calculable.
    /// </summary>
    public TimeSpan? EstimatedTimeRemaining { get; init; }

    /// <summary>
    /// Error or decline reason when <see cref="State"/> is <see cref="TransferState.Failed"/> or <see cref="TransferState.Declined"/>.
    /// </summary>
    public string? Message { get; init; }

    /// <summary>
    /// Overall completion percentage from 0 to 100.
    /// </summary>
    public double ProgressPercentage =>
        TotalBytes > 0
            ? Math.Clamp((double)BytesTransferred / TotalBytes * 100.0, 0.0, 100.0)
            : State == TransferState.Completed
                ? 100.0
                : 0.0;
}

/// <summary>
/// Final outcome of a completed, declined, cancelled, or failed transfer session.
/// </summary>
public sealed record TransferResult(
    Guid SessionId,
    TransferState State,
    long BytesTransferred,
    int FilesTransferred,
    int DirectoriesCreated,
    string? Message = null);
