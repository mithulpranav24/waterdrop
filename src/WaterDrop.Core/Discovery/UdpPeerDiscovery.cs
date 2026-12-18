using System.Net;
using System.Net.Sockets;
using WaterDrop.Core.Networking;

namespace WaterDrop.Core.Discovery;

/// <summary>
/// Configuration options for <see cref="UdpPeerDiscovery"/>.
/// </summary>
public sealed record UdpPeerDiscoveryOptions
{
    /// <summary>
    /// Local device identifier advertised in beacons (self-beacons are ignored).
    /// </summary>
    public required Guid DeviceId { get; init; }

    /// <summary>
    /// Local display name advertised in beacons.
    /// </summary>
    public required string DeviceName { get; init; }

    /// <summary>
    /// Local TCP port where the transfer server is listening.
    /// </summary>
    public ushort TransferPort { get; init; } = WaterDropProtocol.DefaultTransferPort;

    /// <summary>
    /// UDP port bound for receiving discovery beacons (0 assigns an ephemeral port for testing).
    /// </summary>
    public ushort DiscoveryPort { get; init; } = WaterDropProtocol.DefaultDiscoveryPort;

    /// <summary>
    /// Interval between periodic outgoing beacons.
    /// </summary>
    public TimeSpan BeaconInterval { get; init; } = WaterDropProtocol.DefaultBeaconInterval;

    /// <summary>
    /// TTL before an unobserved link or peer expires.
    /// </summary>
    public TimeSpan PeerTtl { get; init; } = WaterDropProtocol.DefaultPeerTtl;

    /// <summary>
    /// Reserved protocol capability flags advertised in outgoing beacons.
    /// </summary>
    public ProtocolCapabilities Flags { get; init; } = ProtocolCapabilities.None;

    /// <summary>
    /// Whether to broadcast across eligible local network adapters.
    /// </summary>
    public bool BroadcastOnAdapters { get; init; } = true;

    /// <summary>
    /// Optional explicit UDP endpoints (useful for loopback integration testing).
    /// </summary>
    public IReadOnlyList<IPEndPoint> AdditionalBroadcastTargets { get; init; } = [];
}

/// <summary>
/// Thread-safe peer table that merges multi-interface beacons and expires stale peers by TTL.
/// </summary>
public sealed class PeerDiscoveryTable
{
    private readonly Guid _localDeviceId;
    private readonly TimeSpan _peerTtl;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, PeerEntry> _peers = [];

    /// <summary>
    /// Initializes a new peer discovery table.
    /// </summary>
    public PeerDiscoveryTable(Guid localDeviceId, TimeSpan peerTtl, TimeProvider? timeProvider = null)
    {
        _localDeviceId = localDeviceId;
        _peerTtl = peerTtl > TimeSpan.Zero ? peerTtl : WaterDropProtocol.DefaultPeerTtl;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Records an observed beacon from a remote IPv4 address and returns whether the visible peer list changed.
    /// </summary>
    public bool RecordBeacon(DiscoveryBeacon beacon, IPAddress sourceAddress)
    {
        ArgumentNullException.ThrowIfNull(beacon);
        ArgumentNullException.ThrowIfNull(sourceAddress);

        if (beacon.DeviceId == _localDeviceId)
        {
            return false;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        IPAddress normalizedAddress = sourceAddress.IsIPv4MappedToIPv6
            ? sourceAddress.MapToIPv4()
            : sourceAddress;

        lock (_sync)
        {
            bool changed = false;
            if (!_peers.TryGetValue(beacon.DeviceId, out PeerEntry? entry))
            {
                entry = new PeerEntry(beacon.DeviceId);
                _peers[beacon.DeviceId] = entry;
                changed = true;
            }

            if (!string.Equals(entry.DeviceName, beacon.DeviceName, StringComparison.Ordinal) ||
                entry.ProtocolVersion != beacon.ProtocolVersion ||
                entry.Flags != (ProtocolCapabilities)beacon.Flags ||
                entry.TransferPort != beacon.TransferPort)
            {
                changed = true;
            }

            entry.DeviceName = beacon.DeviceName;
            entry.ProtocolVersion = beacon.ProtocolVersion;
            entry.Flags = (ProtocolCapabilities)beacon.Flags;
            entry.TransferPort = beacon.TransferPort;

            PeerLink updatedLink = new(normalizedAddress, beacon.LinkType, beacon.LinkSpeedMbps, now);
            PeerLink? previousBest = entry.GetBestLink();

            if (!entry.Links.TryGetValue(normalizedAddress, out PeerLink? existingLink) ||
                existingLink.LinkType != updatedLink.LinkType ||
                existingLink.LinkSpeedMbps != updatedLink.LinkSpeedMbps)
            {
                changed = true;
            }

            entry.Links[normalizedAddress] = updatedLink;
            PeerLink? newBest = entry.GetBestLink();
            if (previousBest?.Address.Equals(newBest?.Address) != true)
            {
                changed = true;
            }

            return changed;
        }
    }

    /// <summary>
    /// Removes expired links and peers whose TTL elapsed, returning true if any peer was removed or downgraded.
    /// </summary>
    public bool PurgeExpired()
    {
        DateTimeOffset cutoff = _timeProvider.GetUtcNow() - _peerTtl;

        lock (_sync)
        {
            bool changed = false;
            List<Guid>? expiredPeerIds = null;

            foreach ((Guid deviceId, PeerEntry entry) in _peers)
            {
                PeerLink? previousBest = entry.GetBestLink();
                List<IPAddress>? expiredAddresses = null;

                foreach ((IPAddress address, PeerLink link) in entry.Links)
                {
                    if (link.LastSeenUtc < cutoff)
                    {
                        expiredAddresses ??= [];
                        expiredAddresses.Add(address);
                    }
                }

                if (expiredAddresses is not null)
                {
                    foreach (IPAddress address in expiredAddresses)
                    {
                        entry.Links.Remove(address);
                    }

                    changed = true;
                }

                if (entry.Links.Count == 0)
                {
                    expiredPeerIds ??= [];
                    expiredPeerIds.Add(deviceId);
                    changed = true;
                }
                else if (previousBest?.Address.Equals(entry.GetBestLink()?.Address) != true)
                {
                    changed = true;
                }
            }

            if (expiredPeerIds is not null)
            {
                foreach (Guid deviceId in expiredPeerIds)
                {
                    _peers.Remove(deviceId);
                }
            }

            return changed;
        }
    }

    /// <summary>
    /// Returns a snapshot of currently active peers ordered by link priority and name.
    /// </summary>
    public IReadOnlyList<DiscoveredPeer> GetPeers()
    {
        lock (_sync)
        {
            List<DiscoveredPeer> results = new(_peers.Count);
            foreach (PeerEntry entry in _peers.Values)
            {
                DiscoveredPeer? peer = entry.ToDiscoveredPeer();
                if (peer is not null)
                {
                    results.Add(peer);
                }
            }

            results.Sort(ComparePeers);
            return results;
        }
    }

    private static int ComparePeers(DiscoveredPeer left, DiscoveredPeer right)
    {
        int linkCompare = NetworkAdapterSelector.CompareLinkPriority(
            left.ActiveLink.LinkType,
            left.ActiveLink.LinkSpeedMbps,
            right.ActiveLink.LinkType,
            right.ActiveLink.LinkSpeedMbps);

        return linkCompare != 0
            ? linkCompare
            : string.Compare(left.DeviceName, right.DeviceName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class PeerEntry(Guid deviceId)
    {
        public Guid DeviceId { get; } = deviceId;
        public string DeviceName { get; set; } = string.Empty;
        public ushort ProtocolVersion { get; set; }
        public ProtocolCapabilities Flags { get; set; }
        public ushort TransferPort { get; set; }
        public Dictionary<IPAddress, PeerLink> Links { get; } = [];

        public PeerLink? GetBestLink()
        {
            PeerLink? best = null;
            foreach (PeerLink candidate in Links.Values)
            {
                if (best is null || IsBetterLink(candidate, best))
                {
                    best = candidate;
                }
            }

            return best;
        }

        public DiscoveredPeer? ToDiscoveredPeer()
        {
            PeerLink? active = GetBestLink();
            if (active is null)
            {
                return null;
            }

            List<PeerLink> sortedLinks = [.. Links.Values];
            sortedLinks.Sort((left, right) =>
            {
                int priority = NetworkAdapterSelector.CompareLinkPriority(
                    left.LinkType,
                    left.LinkSpeedMbps,
                    right.LinkType,
                    right.LinkSpeedMbps);

                return priority != 0
                    ? priority
                    : right.LastSeenUtc.CompareTo(left.LastSeenUtc);
            });

            return new DiscoveredPeer(
                DeviceId,
                DeviceName,
                ProtocolVersion,
                Flags,
                TransferPort,
                active,
                sortedLinks);
        }

        private static bool IsBetterLink(PeerLink candidate, PeerLink current)
        {
            int compare = NetworkAdapterSelector.CompareLinkPriority(
                candidate.LinkType,
                candidate.LinkSpeedMbps,
                current.LinkType,
                current.LinkSpeedMbps);

            if (compare != 0)
            {
                return compare < 0;
            }

            return candidate.LastSeenUtc > current.LastSeenUtc;
        }
    }
}

/// <summary>
/// UDP broadcast peer discovery service supporting multi-homed interfaces and TTL expiry.
/// </summary>
public sealed class UdpPeerDiscovery : IAsyncDisposable
{
    private readonly UdpPeerDiscoveryOptions _options;
    private readonly PeerDiscoveryTable _table;
    private readonly Func<IReadOnlyList<NetworkAdapterInfo>> _adapterProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _configSync = new();
    private readonly Lock _replySync = new();
    private readonly Dictionary<IPAddress, DateTimeOffset> _lastUnicastReplyByAddress = [];

    private string _deviceName;
    private ushort _transferPort;
    private UdpClient? _listener;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _beaconTask;

    /// <summary>
    /// Initializes a new UDP peer discovery service.
    /// </summary>
    public UdpPeerDiscovery(
        UdpPeerDiscoveryOptions options,
        Func<IReadOnlyList<NetworkAdapterInfo>>? adapterProvider = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.DeviceId == Guid.Empty)
        {
            throw new ArgumentException("DeviceId must be a non-empty GUID.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.DeviceName))
        {
            throw new ArgumentException("DeviceName cannot be empty.", nameof(options));
        }

        _options = options;
        _deviceName = options.DeviceName;
        _transferPort = options.TransferPort;
        _table = new PeerDiscoveryTable(options.DeviceId, options.PeerTtl, timeProvider);
        _adapterProvider = adapterProvider ?? NetworkAdapterSelector.GetEligibleAdapters;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Raised whenever a peer joins, updates its active link/name, or expires.
    /// </summary>
    public event EventHandler<IReadOnlyList<DiscoveredPeer>>? PeersChanged;

    /// <summary>
    /// Gets the actual UDP port bound by the discovery listener after <see cref="Start"/>.
    /// </summary>
    public int BoundPort { get; private set; }

    /// <summary>
    /// Gets a snapshot of currently active discovered peers.
    /// </summary>
    public IReadOnlyList<DiscoveredPeer> GetPeers() => _table.GetPeers();

    /// <summary>
    /// Updates the advertised device name and transfer port at runtime.
    /// </summary>
    public void UpdateLocalIdentity(string deviceName, ushort transferPort)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            throw new ArgumentException("DeviceName cannot be empty.", nameof(deviceName));
        }

        if (transferPort == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(transferPort));
        }

        lock (_configSync)
        {
            _deviceName = deviceName.Trim();
            _transferPort = transferPort;
        }
    }

    /// <summary>
    /// Starts listening for beacons and broadcasting periodic presence beacons.
    /// </summary>
    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        UdpClient listener = new(AddressFamily.InterNetwork);
        listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.EnableBroadcast = true;
        listener.Client.Bind(new IPEndPoint(IPAddress.Any, _options.DiscoveryPort));

        _listener = listener;
        BoundPort = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;

        _cts = new CancellationTokenSource();
        _receiveTask = ReceiveLoopAsync(listener, _cts.Token);
        _beaconTask = BeaconLoopAsync(_cts.Token);
    }

    /// <summary>
    /// Immediately broadcasts a discovery beacon cycle across active adapters and configured targets.
    /// </summary>
    public async Task BroadcastOnceAsync(CancellationToken cancellationToken = default)
    {
        string deviceName;
        ushort transferPort;
        lock (_configSync)
        {
            deviceName = _deviceName;
            transferPort = _transferPort;
        }

        if (_options.BroadcastOnAdapters)
        {
            IReadOnlyList<NetworkAdapterInfo> adapters = _adapterProvider();
            foreach (NetworkAdapterInfo adapter in adapters)
            {
                DiscoveryBeacon beacon = new(
                    WaterDropProtocol.ProtocolVersion,
                    (uint)_options.Flags,
                    _options.DeviceId,
                    deviceName,
                    transferPort,
                    adapter.LinkType,
                    adapter.LinkSpeedMbps);

                byte[] payload = beacon.ToUtf8Bytes();
                await SendOnAdapterAsync(adapter, payload, cancellationToken).ConfigureAwait(false);
            }
        }

        if (_options.AdditionalBroadcastTargets.Count > 0)
        {
            DiscoveryBeacon fallbackBeacon = new(
                WaterDropProtocol.ProtocolVersion,
                (uint)_options.Flags,
                _options.DeviceId,
                deviceName,
                transferPort,
                LinkType.Ethernet,
                1000);

            byte[] payload = fallbackBeacon.ToUtf8Bytes();
            foreach (IPEndPoint target in _options.AdditionalBroadcastTargets)
            {
                await SendToTargetAsync(target, payload, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Stops listening and broadcasting discovery beacons.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);

        _listener?.Dispose();
        _listener = null;

        if (_receiveTask is not null)
        {
            await _receiveTask.ConfigureAwait(false);
        }

        if (_beaconTask is not null)
        {
            await _beaconTask.ConfigureAwait(false);
        }

        _cts.Dispose();
        _cts = null;
        _receiveTask = null;
        _beaconTask = null;
        BoundPort = 0;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task ReceiveLoopAsync(UdpClient listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await listener.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (DiscoveryBeacon.TryParse(result.Buffer, out DiscoveryBeacon? beacon) &&
                    beacon is not null &&
                    beacon.DeviceId != _options.DeviceId)
                {
                    if (_table.RecordBeacon(beacon, result.RemoteEndPoint.Address))
                    {
                        PeersChanged?.Invoke(this, _table.GetPeers());
                    }

                    await TrySendUnicastReplyAsync(result.RemoteEndPoint, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                // Transient socket errors (e.g., interface reset or ICMP port unreachable) should not kill discovery.
            }
        }
    }

    private async Task BeaconLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(_options.BeaconInterval);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await BroadcastOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                // Ignore transient adapter changes during beacon broadcast.
            }

            if (_table.PurgeExpired())
            {
                PeersChanged?.Invoke(this, _table.GetPeers());
            }

            PruneExpiredReplyTimestamps();

            try
            {
                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TrySendUnicastReplyAsync(IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        IPAddress remoteAddress = remoteEndPoint.Address.IsIPv4MappedToIPv6
            ? remoteEndPoint.Address.MapToIPv4()
            : remoteEndPoint.Address;

        if (remoteAddress.AddressFamily != AddressFamily.InterNetwork)
        {
            return;
        }

        int replyPort = _options.DiscoveryPort > 0 ? _options.DiscoveryPort : remoteEndPoint.Port;
        if (replyPort is <= 0 or > ushort.MaxValue)
        {
            return;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        TimeSpan minInterval = _options.BeaconInterval > TimeSpan.Zero
            ? _options.BeaconInterval
            : WaterDropProtocol.DefaultBeaconInterval;

        lock (_replySync)
        {
            if (_lastUnicastReplyByAddress.TryGetValue(remoteAddress, out DateTimeOffset lastReply) &&
                now - lastReply < minInterval)
            {
                return;
            }

            _lastUnicastReplyByAddress[remoteAddress] = now;
        }

        string deviceName;
        ushort transferPort;
        lock (_configSync)
        {
            deviceName = _deviceName;
            transferPort = _transferPort;
        }

        LinkType linkType = LinkType.Ethernet;
        long linkSpeedMbps = 1000;

        if (_options.BroadcastOnAdapters)
        {
            IReadOnlyList<NetworkAdapterInfo> adapters = _adapterProvider();
            NetworkAdapterInfo? bestAdapter = SelectAdapterForRemote(adapters, remoteAddress);
            if (bestAdapter is null)
            {
                return;
            }

            linkType = bestAdapter.LinkType;
            linkSpeedMbps = bestAdapter.LinkSpeedMbps;
        }

        DiscoveryBeacon replyBeacon = new(
            WaterDropProtocol.ProtocolVersion,
            (uint)_options.Flags,
            _options.DeviceId,
            deviceName,
            transferPort,
            linkType,
            linkSpeedMbps);

        byte[] payload = replyBeacon.ToUtf8Bytes();
        await SendToTargetAsync(new IPEndPoint(remoteAddress, replyPort), payload, cancellationToken)
            .ConfigureAwait(false);
    }

    private void PruneExpiredReplyTimestamps()
    {
        TimeSpan ttl = _options.PeerTtl > TimeSpan.Zero
            ? _options.PeerTtl
            : WaterDropProtocol.DefaultPeerTtl;
        DateTimeOffset cutoff = _timeProvider.GetUtcNow() - ttl;

        lock (_replySync)
        {
            List<IPAddress>? expired = null;
            foreach ((IPAddress address, DateTimeOffset timestamp) in _lastUnicastReplyByAddress)
            {
                if (timestamp < cutoff)
                {
                    expired ??= [];
                    expired.Add(address);
                }
            }

            if (expired is not null)
            {
                foreach (IPAddress address in expired)
                {
                    _lastUnicastReplyByAddress.Remove(address);
                }
            }
        }
    }

    private static NetworkAdapterInfo? SelectAdapterForRemote(
        IReadOnlyList<NetworkAdapterInfo> adapters,
        IPAddress remoteAddress)
    {
        if (adapters.Count == 0)
        {
            return null;
        }

        foreach (NetworkAdapterInfo adapter in adapters)
        {
            if (IsInSameSubnet(adapter.IPv4Address, adapter.SubnetMask, remoteAddress))
            {
                return adapter;
            }
        }

        return adapters[0];
    }

    private static bool IsInSameSubnet(IPAddress localAddress, IPAddress mask, IPAddress remoteAddress)
    {
        byte[] localBytes = localAddress.GetAddressBytes();
        byte[] maskBytes = mask.GetAddressBytes();
        byte[] remoteBytes = remoteAddress.GetAddressBytes();

        if (localBytes.Length != 4 || maskBytes.Length != 4 || remoteBytes.Length != 4)
        {
            return false;
        }

        for (int i = 0; i < 4; i++)
        {
            if ((localBytes[i] & maskBytes[i]) != (remoteBytes[i] & maskBytes[i]))
            {
                return false;
            }
        }

        return true;
    }

    private async Task SendOnAdapterAsync(
        NetworkAdapterInfo adapter,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        try
        {
            using UdpClient sender = new(new IPEndPoint(adapter.IPv4Address, 0));
            sender.EnableBroadcast = true;
            IPEndPoint destination = new(adapter.BroadcastAddress, _options.DiscoveryPort);
            await sender.SendAsync(payload, destination, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            // Adapter may have disconnected mid-cycle.
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task SendToTargetAsync(
        IPEndPoint target,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_listener is not null)
            {
                await _listener.SendAsync(payload, target, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                using UdpClient sender = new(AddressFamily.InterNetwork);
                sender.EnableBroadcast = true;
                await sender.SendAsync(payload, target, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
