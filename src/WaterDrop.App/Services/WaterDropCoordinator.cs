using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WaterDrop.App.ViewModels;
using WaterDrop.Core.Discovery;
using WaterDrop.Core.Transfer;
using WaterDrop.Core.Trust;
using WaterDrop.Core.Updates;

namespace WaterDrop.App.Services;

/// <summary>
/// User decision returned by the incoming transfer approval dialog.
/// </summary>
public sealed record IncomingOfferResolution(bool Accepted, bool TrustDevice, string? DeclineReason = null);

/// <summary>
/// Coordinates local device identity, peer discovery, queued outgoing transfers, incoming transfers, updates, and diagnostics.
/// </summary>
public sealed class WaterDropCoordinator : IAsyncDisposable
{
    private readonly LocalDeviceStore _localDeviceStore;
    private readonly TrustedDeviceStore _trustedDeviceStore;
    private readonly TransferHistoryStore _transferHistoryStore;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _outgoingCancellations = new();
    private readonly SemaphoreSlim _outgoingQueueGate = new(1, 1);
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromMinutes(10) };

    private DispatcherQueue? _dispatcherQueue;
    private UdpPeerDiscovery? _discovery;
    private TcpTransferServer? _transferServer;
    private TcpTransferClient? _transferClient;
    private bool _started;

    public WaterDropCoordinator(
        LocalDeviceStore localDeviceStore,
        TrustedDeviceStore trustedDeviceStore,
        TransferHistoryStore transferHistoryStore)
    {
        _localDeviceStore = localDeviceStore;
        _trustedDeviceStore = trustedDeviceStore;
        _transferHistoryStore = transferHistoryStore;
        Identity = _localDeviceStore.LoadOrCreate();
        Directory.CreateDirectory(Identity.DefaultSaveFolder);
        AppVersion = ResolveAppVersion();
    }

    /// <summary>
    /// Gets the current persisted local device identity and preferences.
    /// </summary>
    public LocalDeviceIdentity Identity { get; private set; }

    /// <summary>
    /// Gets the normalized running application semantic version (e.g. "1.0.0").
    /// </summary>
    public string AppVersion { get; }

    /// <summary>
    /// Gets whether speed displays prefer Mbps over MB/s.
    /// </summary>
    public bool PreferMbps => Identity.PreferMbps;

    /// <summary>
    /// Gets whether automatic startup update checks are enabled.
    /// </summary>
    public bool AutoCheckUpdates => Identity.AutoCheckUpdates;

    /// <summary>
    /// Gets whether verified updates should be automatically downloaded and installed.
    /// </summary>
    public bool AutoInstallUpdates => Identity.AutoInstallUpdates;

    /// <summary>
    /// Gets discovered peers on nearby network links.
    /// </summary>
    public ObservableCollection<PeerItemViewModel> Peers { get; } = [];

    /// <summary>
    /// Gets active and persisted transfer sessions.
    /// </summary>
    public ObservableCollection<TransferItemViewModel> Transfers { get; } = [];

    /// <summary>
    /// Gets currently active or recently completed incoming transfers surfaced on the main page.
    /// </summary>
    public ObservableCollection<TransferItemViewModel> VisibleIncomingTransfers { get; } = [];

    /// <summary>
    /// Gets trusted devices managed by the user.
    /// </summary>
    public ObservableCollection<TrustedDeviceItemViewModel> TrustedDevices { get; } = [];

    /// <summary>
    /// Gets the active UDP discovery port once started.
    /// </summary>
    public int ActiveDiscoveryPort => _discovery?.BoundPort ?? 0;

    /// <summary>
    /// Gets the active TCP transfer port once started.
    /// </summary>
    public int ActiveTransferPort => _transferServer?.BoundPort ?? 0;

    /// <summary>
    /// Gets any non-fatal startup warning (for example, if discovery port could not be bound).
    /// </summary>
    public string? StartupWarning { get; private set; }

    /// <summary>
    /// Callback invoked on the UI thread when an incoming offer requires manual user approval.
    /// </summary>
    public Func<TransferOffer, Task<IncomingOfferResolution>>? ApprovalPromptAsync { get; set; }

    /// <summary>
    /// Raised when the coordinator state, peers, identity, or active transfer counts change.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Starts the TCP transfer server and UDP peer discovery services.
    /// </summary>
    public void Start(DispatcherQueue dispatcherQueue)
    {
        if (_started)
        {
            return;
        }

        _dispatcherQueue = dispatcherQueue;
        _started = true;
        LoadPersistedHistory();
        ReloadTrustedDevices();

        _transferClient = new TcpTransferClient(Identity.DeviceId, Identity.DeviceName);

        IProgress<TransferProgress> serverProgress = new DirectProgress<TransferProgress>(HandleTransferProgress);
        _transferServer = StartTransferServer(Identity.TransferPort, serverProgress);

        ushort effectiveTransferPort = _transferServer.BoundPort > 0
            ? (ushort)_transferServer.BoundPort
            : Identity.TransferPort;

        _discovery = StartDiscovery(effectiveTransferPort);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Returns true if the remote device is in the trust store.
    /// </summary>
    public bool IsDeviceTrusted(Guid deviceId) => _trustedDeviceStore.IsTrusted(deviceId);

    /// <summary>
    /// Returns true if the remote device is trusted and configured for auto-accept.
    /// </summary>
    public bool IsAutoAcceptEnabled(Guid deviceId) => _trustedDeviceStore.ShouldAutoAccept(deviceId);

    /// <summary>
    /// Queues and executes an outgoing transfer to a discovered peer, returning the created session identifier immediately.
    /// </summary>
    public async Task<(Guid SessionId, Task<TransferResult> Completion)> EnqueueSendAsync(
        DiscoveredPeer peer,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(paths);

        if (_transferClient is null)
        {
            throw new InvalidOperationException("Coordinator has not been started.");
        }

        TransferBatch batch = await Task.Run(() => TransferManifestBuilder.BuildFromPaths(paths));
        Guid sessionId = Guid.NewGuid();
        CancellationTokenSource cts = new();
        _outgoingCancellations[sessionId] = cts;

        TransferProgress queuedProgress = new()
        {
            SessionId = sessionId,
            Direction = TransferDirection.Send,
            PeerDeviceId = peer.DeviceId,
            PeerDeviceName = peer.DeviceName,
            State = TransferState.Queued,
            BytesTransferred = 0,
            TotalBytes = batch.TotalBytes,
            FilesCompleted = 0,
            TotalFiles = batch.Files.Count,
            Message = "Waiting for active outgoing transfer to finish..."
        };

        HandleTransferProgress(queuedProgress);

        Task<TransferResult> completion = ExecuteQueuedSendAsync(sessionId, peer, batch, cts);
        return (sessionId, completion);
    }

    /// <summary>
    /// Dismisses a finished incoming transfer banner from the Nearby workspace (keeps it in Transfers history).
    /// </summary>
    public void DismissIncomingCard(Guid sessionId)
    {
        RunOnUi(() =>
        {
            TransferItemViewModel? item = VisibleIncomingTransfers.FirstOrDefault(t => t.SessionId == sessionId);
            if (item is not null && !item.IsActive)
            {
                VisibleIncomingTransfers.Remove(item);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    /// <summary>
    /// Cancels an active or queued send or receive transfer session.
    /// </summary>
    public void CancelTransfer(Guid sessionId)
    {
        if (_outgoingCancellations.TryGetValue(sessionId, out CancellationTokenSource? cts))
        {
            cts.Cancel();
            return;
        }

        _transferServer?.CancelSession(sessionId);
    }

    /// <summary>
    /// Clears finished, declined, cancelled, and failed transfers from both the UI and persisted history.
    /// </summary>
    public void ClearCompletedTransfers()
    {
        _transferHistoryStore.Clear();

        RunOnUi(() =>
        {
            for (int i = Transfers.Count - 1; i >= 0; i--)
            {
                if (!Transfers[i].IsActive)
                {
                    Transfers.RemoveAt(i);
                }
            }

            for (int i = VisibleIncomingTransfers.Count - 1; i >= 0; i--)
            {
                if (!VisibleIncomingTransfers[i].IsActive)
                {
                    VisibleIncomingTransfers.RemoveAt(i);
                }
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// Immediately triggers a discovery beacon broadcast across active adapters.
    /// </summary>
    public async Task RefreshDiscoveryAsync()
    {
        if (_discovery is not null)
        {
            await _discovery.BroadcastOnceAsync();
        }
    }

    /// <summary>
    /// Updates and persists the local device name and default destination folder.
    /// </summary>
    public void UpdateSettings(string deviceName, string defaultSaveFolder)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            throw new ArgumentException("Device name cannot be empty.", nameof(deviceName));
        }

        if (string.IsNullOrWhiteSpace(defaultSaveFolder))
        {
            throw new ArgumentException("Default save folder cannot be empty.", nameof(defaultSaveFolder));
        }

        string trimmedName = deviceName.Trim();
        string fullFolder = Path.GetFullPath(defaultSaveFolder.Trim());
        Directory.CreateDirectory(fullFolder);

        Identity = Identity with
        {
            DeviceName = trimmedName,
            DefaultSaveFolder = fullFolder
        };

        _localDeviceStore.Save(Identity);
        _transferClient = new TcpTransferClient(Identity.DeviceId, Identity.DeviceName);

        ushort effectivePort = _transferServer?.BoundPort > 0
            ? (ushort)_transferServer.BoundPort
            : Identity.TransferPort;
        _discovery?.UpdateLocalIdentity(Identity.DeviceName, effectivePort);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Updates whether transfer speeds are displayed in Mbps instead of MB/s.
    /// </summary>
    public void SetPreferMbps(bool preferMbps)
    {
        if (Identity.PreferMbps == preferMbps)
        {
            return;
        }

        Identity = Identity with { PreferMbps = preferMbps };
        _localDeviceStore.Save(Identity);

        RunOnUi(() =>
        {
            foreach (TransferItemViewModel item in Transfers)
            {
                item.SetSpeedUnitPreference(preferMbps);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// Updates automatic update check preference.
    /// </summary>
    public void SetAutoCheckUpdates(bool enabled)
    {
        if (Identity.AutoCheckUpdates == enabled)
        {
            return;
        }

        Identity = Identity with { AutoCheckUpdates = enabled };
        _localDeviceStore.Save(Identity);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Updates automatic download &amp; install update preference.
    /// </summary>
    public void SetAutoInstallUpdates(bool enabled)
    {
        if (Identity.AutoInstallUpdates == enabled)
        {
            return;
        }

        Identity = Identity with { AutoInstallUpdates = enabled };
        _localDeviceStore.Save(Identity);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Checks GitHub Releases (or WATERDROP_UPDATE_URL override) for a newer version of WaterDrop.
    /// </summary>
    public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        string? overrideUrl = Environment.GetEnvironmentVariable("WATERDROP_UPDATE_URL");
        return GitHubReleaseUpdater.CheckForUpdatesAsync(_httpClient, AppVersion, overrideUrl, cancellationToken);
    }

    /// <summary>
    /// Downloads and SHA-256-verifies the update installer, launches it silently, and closes the running app.
    /// </summary>
    public async Task DownloadAndInstallUpdateAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string updatesDir = Path.Combine(LocalDeviceStore.GetDefaultDataDirectory(), "updates");
        string installerPath = await GitHubReleaseUpdater.DownloadAndVerifyInstallerAsync(
            _httpClient,
            update,
            updatesDir,
            progress,
            cancellationToken);

        string installScopeFlag = IsInstalledPerMachine() ? "/ALLUSERS" : "/CURRENTUSER";

        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = $"/SILENT {installScopeFlag} /CLOSEAPPLICATIONS /SUPPRESSMSGBOXES /LAUNCHAFTER=1",
            UseShellExecute = true
        });

        RunOnUi(() => Application.Current.Exit());
    }

    private static bool IsInstalledPerMachine()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return !string.IsNullOrWhiteSpace(programFiles) &&
            AppContext.BaseDirectory.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Updates the auto-accept setting for a trusted peer in-place without rebuilding the UI list.
    /// </summary>
    public void SetTrustedDeviceAutoAccept(Guid deviceId, bool autoAccept)
    {
        if (_trustedDeviceStore.SetAutoAccept(deviceId, autoAccept))
        {
            TrustedDevice? updated = _trustedDeviceStore.GetOrDefault(deviceId);
            if (updated is not null)
            {
                RunOnUi(() =>
                {
                    TrustedDeviceItemViewModel? vm = TrustedDevices.FirstOrDefault(d => d.DeviceId == deviceId);
                    vm?.SyncFromStore(updated);
                });
            }
        }
    }

    /// <summary>
    /// Removes a peer from the trusted devices store.
    /// </summary>
    public void RemoveTrustedDevice(Guid deviceId)
    {
        if (_trustedDeviceStore.Remove(deviceId))
        {
            ReloadTrustedDevices();
            RefreshPeerTrustBadges();
        }
    }

    /// <summary>
    /// Returns the number of currently active transfers.
    /// </summary>
    public int GetActiveTransferCount() => Transfers.Count(t => t.IsActive);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (CancellationTokenSource cts in _outgoingCancellations.Values)
        {
            await cts.CancelAsync();
        }

        if (_discovery is not null)
        {
            await _discovery.DisposeAsync();
            _discovery = null;
        }

        if (_transferServer is not null)
        {
            await _transferServer.DisposeAsync();
            _transferServer = null;
        }

        _httpClient.Dispose();
        _outgoingQueueGate.Dispose();
    }

    private static string ResolveAppVersion()
    {
        Assembly assembly = typeof(WaterDropCoordinator).Assembly;
        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            return GitHubReleaseUpdater.NormalizeVersionString(infoVersion);
        }

        Version? asmVersion = assembly.GetName().Version;
        return asmVersion is not null
            ? $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}"
            : "1.0.0";
    }

    private async Task<TransferResult> ExecuteQueuedSendAsync(
        Guid sessionId,
        DiscoveredPeer peer,
        TransferBatch batch,
        CancellationTokenSource cts)
    {
        try
        {
            await _outgoingQueueGate.WaitAsync(cts.Token);
            try
            {
                IProgress<TransferProgress> progress = new DirectProgress<TransferProgress>(HandleTransferProgress);
                return await _transferClient!.SendAsync(
                    peer.TransferEndPoint,
                    peer.DeviceId,
                    peer.DeviceName,
                    batch,
                    progress,
                    sessionId,
                    cts.Token);
            }
            finally
            {
                _outgoingQueueGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            const string cancelMessage = "Transfer cancelled while queued.";
            HandleTransferProgress(new TransferProgress
            {
                SessionId = sessionId,
                Direction = TransferDirection.Send,
                PeerDeviceId = peer.DeviceId,
                PeerDeviceName = peer.DeviceName,
                State = TransferState.Cancelled,
                BytesTransferred = 0,
                TotalBytes = batch.TotalBytes,
                FilesCompleted = 0,
                TotalFiles = batch.Files.Count,
                Message = cancelMessage
            });
            return new TransferResult(sessionId, TransferState.Cancelled, 0, 0, 0, cancelMessage);
        }
        finally
        {
            _outgoingCancellations.TryRemove(sessionId, out _);
            cts.Dispose();
        }
    }

    private void LoadPersistedHistory()
    {
        IReadOnlyList<TransferHistoryEntry> entries = _transferHistoryStore.GetAll();
        RunOnUi(() =>
        {
            Transfers.Clear();
            foreach (TransferHistoryEntry entry in entries)
            {
                TransferItemViewModel vm = new(entry, Identity.PreferMbps, CancelTransfer)
                {
                    IsPersisted = true
                };
                Transfers.Add(vm);
            }
        });
    }

    private TcpTransferServer StartTransferServer(ushort preferredPort, IProgress<TransferProgress> progress)
    {
        TcpTransferServer server = new(preferredPort, AuthorizeIncomingOfferAsync, progress);
        try
        {
            server.Start();
            return server;
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            StartupWarning = $"Port {preferredPort} was busy ({ex.Message}); bound fallback TCP port.";
            TcpTransferServer fallback = new(0, AuthorizeIncomingOfferAsync, progress);
            fallback.Start();
            return fallback;
        }
    }

    private UdpPeerDiscovery StartDiscovery(ushort transferPort)
    {
        UdpPeerDiscoveryOptions options = new()
        {
            DeviceId = Identity.DeviceId,
            DeviceName = Identity.DeviceName,
            TransferPort = transferPort,
            DiscoveryPort = Identity.DiscoveryPort
        };

        UdpPeerDiscovery discovery = new(options);
        discovery.PeersChanged += OnPeersChanged;

        try
        {
            discovery.Start();
            return discovery;
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            StartupWarning = $"Discovery port {Identity.DiscoveryPort} could not be bound: {ex.Message}";
            return discovery;
        }
    }

    private async Task<TransferDecision> AuthorizeIncomingOfferAsync(
        TransferOffer offer,
        CancellationToken cancellationToken)
    {
        if (_trustedDeviceStore.ShouldAutoAccept(offer.SenderDeviceId))
        {
            _trustedDeviceStore.TouchLastSeen(offer.SenderDeviceId, offer.SenderDeviceName);
            ReloadTrustedDevices();
            return TransferDecision.Accept(Identity.DefaultSaveFolder);
        }

        Func<TransferOffer, Task<IncomingOfferResolution>>? prompt = ApprovalPromptAsync;
        if (prompt is null || _dispatcherQueue is null)
        {
            return TransferDecision.Decline("Recipient UI is not ready to accept transfers.");
        }

        TaskCompletionSource<IncomingOfferResolution> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration reg = cancellationToken.Register(() =>
            tcs.TrySetCanceled(cancellationToken));

        _dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                IncomingOfferResolution resolution = await prompt(offer);
                tcs.TrySetResult(resolution);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        IncomingOfferResolution result = await tcs.Task;
        if (!result.Accepted)
        {
            return TransferDecision.Decline(result.DeclineReason ?? "Transfer declined.");
        }

        if (result.TrustDevice)
        {
            _trustedDeviceStore.TrustDevice(offer.SenderDeviceId, offer.SenderDeviceName, autoAccept: true);
            ReloadTrustedDevices();
            RefreshPeerTrustBadges();
        }
        else if (_trustedDeviceStore.IsTrusted(offer.SenderDeviceId))
        {
            _trustedDeviceStore.TouchLastSeen(offer.SenderDeviceId, offer.SenderDeviceName);
            ReloadTrustedDevices();
        }

        return TransferDecision.Accept(Identity.DefaultSaveFolder);
    }

    private void OnPeersChanged(object? sender, IReadOnlyList<DiscoveredPeer> peers)
    {
        RunOnUi(() =>
        {
            HashSet<Guid> activeIds = [.. peers.Select(p => p.DeviceId)];

            for (int i = Peers.Count - 1; i >= 0; i--)
            {
                if (!activeIds.Contains(Peers[i].DeviceId))
                {
                    Peers.RemoveAt(i);
                }
            }

            foreach (DiscoveredPeer peer in peers)
            {
                bool isTrusted = _trustedDeviceStore.IsTrusted(peer.DeviceId);
                PeerItemViewModel? existing = Peers.FirstOrDefault(p => p.DeviceId == peer.DeviceId);
                if (existing is not null)
                {
                    existing.UpdateFrom(peer, isTrusted);
                }
                else
                {
                    Peers.Add(new PeerItemViewModel(peer, isTrusted));
                }
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RefreshPeerTrustBadges()
    {
        RunOnUi(() =>
        {
            foreach (PeerItemViewModel peerVm in Peers)
            {
                peerVm.IsTrusted = _trustedDeviceStore.IsTrusted(peerVm.DeviceId);
            }
        });
    }

    private void ReloadTrustedDevices()
    {
        IReadOnlyList<TrustedDevice> devices = _trustedDeviceStore.GetAll();
        RunOnUi(() =>
        {
            HashSet<Guid> currentIds = [.. devices.Select(d => d.DeviceId)];

            for (int i = TrustedDevices.Count - 1; i >= 0; i--)
            {
                if (!currentIds.Contains(TrustedDevices[i].DeviceId))
                {
                    TrustedDevices.RemoveAt(i);
                }
            }

            foreach (TrustedDevice device in devices)
            {
                TrustedDeviceItemViewModel? existing = TrustedDevices.FirstOrDefault(d => d.DeviceId == device.DeviceId);
                if (existing is not null)
                {
                    existing.SyncFromStore(device);
                }
                else
                {
                    TrustedDevices.Add(new TrustedDeviceItemViewModel(device, this));
                }
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void HandleTransferProgress(TransferProgress update)
    {
        RunOnUi(() =>
        {
            TransferItemViewModel? existing = Transfers.FirstOrDefault(t => t.SessionId == update.SessionId);
            if (existing is null)
            {
                existing = new TransferItemViewModel(update, Identity.DefaultSaveFolder, Identity.PreferMbps, CancelTransfer);
                Transfers.Insert(0, existing);
            }
            else
            {
                existing.ApplyUpdate(update);
            }

            if (update.Direction == TransferDirection.Receive &&
                update.State != TransferState.Declined)
            {
                if (!VisibleIncomingTransfers.Contains(existing))
                {
                    VisibleIncomingTransfers.Insert(0, existing);
                }
            }

            if (!existing.IsActive && !existing.IsPersisted)
            {
                existing.IsPersisted = true;
                _transferHistoryStore.Upsert(existing.ToHistoryEntry());
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            action();
            return;
        }

        _dispatcherQueue.TryEnqueue(() => action());
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
