using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaterDrop.App.Helpers;
using WaterDrop.App.Services;
using WaterDrop.Core.Transfer;

namespace WaterDrop.App.ViewModels;

/// <summary>
/// ViewModel for the Send &amp; Nearby workspace with inline device list, multi-send progress, and live incoming cards.
/// </summary>
public sealed partial class NearbyViewModel : ObservableObject
{
    private readonly WaterDropCoordinator _coordinator;

    public NearbyViewModel(WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.Peers.CollectionChanged += (_, _) => RefreshPeerCounts();
        _coordinator.VisibleIncomingTransfers.CollectionChanged += (_, _) =>
            HasIncomingTransfers = _coordinator.VisibleIncomingTransfers.Count > 0;
        _coordinator.StateChanged += (_, _) => RefreshBanner();

        HasNoPeers = _coordinator.Peers.Count == 0;
        HasIncomingTransfers = _coordinator.VisibleIncomingTransfers.Count > 0;
        RefreshBanner();
    }

    [ObservableProperty]
    public partial bool IsShowingCompose { get; set; } = true;

    [ObservableProperty]
    public partial bool IsShowingSendingProgress { get; set; }

    [ObservableProperty]
    public partial string LocalDeviceSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NearbySummaryBadge { get; set; } = "Searching nearby...";

    [ObservableProperty]
    public partial string StagedSummary { get; set; } = "Drop files or folders here, or use Add Files / Add Folder.";

    [ObservableProperty]
    public partial bool HasStagedItems { get; set; }

    [ObservableProperty]
    public partial bool HasNoPeers { get; set; } = true;

    [ObservableProperty]
    public partial bool HasIncomingTransfers { get; set; }

    [ObservableProperty]
    public partial bool CanSendToSelectedPeers { get; set; }

    [ObservableProperty]
    public partial string SendSelectedButtonText { get; set; } = "Send to Selected";

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    public ObservableCollection<PeerItemViewModel> Peers => _coordinator.Peers;

    public ObservableCollection<StagedItemViewModel> StagedItems { get; } = [];

    public ObservableCollection<TransferItemViewModel> ActiveSendSessions { get; } = [];

    public ObservableCollection<TransferItemViewModel> VisibleIncomingTransfers => _coordinator.VisibleIncomingTransfers;

    public void AddPaths(IEnumerable<string> paths)
    {
        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(rawPath);
            if (StagedItems.Any(i => string.Equals(i.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (File.Exists(fullPath))
            {
                long size = new FileInfo(fullPath).Length;
                StagedItems.Add(new StagedItemViewModel(fullPath, false, ByteSizeFormatter.FormatBytes(size)));
            }
            else if (Directory.Exists(fullPath))
            {
                StagedItems.Add(new StagedItemViewModel(fullPath, true, "Folder"));
            }
        }

        UpdateStagedSummary();
    }

    public void UpdateSelectedPeerCount()
    {
        int selected = Peers.Count(p => p.IsSelected);
        CanSendToSelectedPeers = selected > 0 && HasStagedItems;
        SendSelectedButtonText = selected > 0
            ? $"Send to {selected} Selected"
            : "Send to Selected";
    }

    [RelayCommand]
    private void ReturnToHome()
    {
        bool hasActive = ActiveSendSessions.Any(s => s.IsActive);
        if (!hasActive)
        {
            StagedItems.Clear();
            foreach (PeerItemViewModel peer in Peers)
            {
                peer.IsSelected = false;
            }

            StatusMessage = string.Empty;
            UpdateStagedSummary();
            UpdateSelectedPeerCount();
        }

        ActiveSendSessions.Clear();
        IsShowingSendingProgress = false;
        IsShowingCompose = true;
    }

    [RelayCommand]
    private void DismissStatus() => StatusMessage = string.Empty;

    [RelayCommand]
    private void RemoveStagedItem(StagedItemViewModel? item)
    {
        if (item is not null && StagedItems.Remove(item))
        {
            UpdateStagedSummary();
        }
    }

    [RelayCommand]
    private void ClearStaged()
    {
        StagedItems.Clear();
        UpdateStagedSummary();
    }

    [RelayCommand]
    private async Task RefreshPeersAsync()
    {
        await _coordinator.RefreshDiscoveryAsync();
        StatusMessage = "Discovery beacon sent across active network links.";
    }

    [RelayCommand]
    private async Task SendToPeerAsync(PeerItemViewModel? peerVm)
    {
        if (peerVm is null)
        {
            return;
        }

        await SendBatchToPeersAsync([peerVm]);
    }

    [RelayCommand]
    private async Task SendToSelectedPeersAsync()
    {
        List<PeerItemViewModel> targets = [.. Peers.Where(p => p.IsSelected)];
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one nearby device.";
            return;
        }

        await SendBatchToPeersAsync(targets);
    }

    [RelayCommand]
    private void DismissIncoming(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _coordinator.DismissIncomingCard(item.SessionId);
        }
    }

    private async Task SendBatchToPeersAsync(List<PeerItemViewModel> targets)
    {
        if (StagedItems.Count == 0)
        {
            StatusMessage = "Add at least one file or folder before sending.";
            return;
        }

        List<string> paths = [.. StagedItems.Select(i => i.FullPath)];
        ActiveSendSessions.Clear();
        StatusMessage = string.Empty;
        IsShowingCompose = false;
        IsShowingSendingProgress = true;

        List<Task<TransferResult>> completions = [];

        foreach (PeerItemViewModel peerVm in targets)
        {
            (Guid sessionId, Task<TransferResult> completion) =
                await _coordinator.EnqueueSendAsync(peerVm.Peer, paths);

            TransferItemViewModel? card = _coordinator.Transfers.FirstOrDefault(t => t.SessionId == sessionId);
            if (card is not null)
            {
                ActiveSendSessions.Add(card);
            }

            completions.Add(completion);
        }

        TransferResult[] results = await Task.WhenAll(completions);

        int completedCount = results.Count(r => r.State == TransferState.Completed);
        bool allSucceeded = completedCount == results.Length;

        if (allSucceeded)
        {
            string targetSummary = targets.Count == 1
                ? targets[0].DeviceName
                : $"{targets.Count} devices";
            StatusMessage = $"Sent {paths.Count} item(s) to {targetSummary}.";

            StagedItems.Clear();
            foreach (PeerItemViewModel p in Peers)
            {
                p.IsSelected = false;
            }

            UpdateStagedSummary();
            UpdateSelectedPeerCount();

            await Task.Delay(1200);
            if (IsShowingSendingProgress)
            {
                ReturnToHome();
            }
        }
        else
        {
            TransferResult? firstIssue = results.FirstOrDefault(r => r.State != TransferState.Completed);
            StatusMessage = firstIssue?.State switch
            {
                TransferState.Declined => "Recipient declined the transfer.",
                TransferState.Cancelled => "Transfer was cancelled.",
                _ => $"Transfer finished with issues: {firstIssue?.Message ?? "Check Transfers tab."}"
            };
        }
    }

    private void RefreshPeerCounts()
    {
        HasNoPeers = _coordinator.Peers.Count == 0;
        NearbySummaryBadge = _coordinator.Peers.Count switch
        {
            0 => "Searching for nearby PCs...",
            1 => "1 nearby PC online",
            _ => $"{_coordinator.Peers.Count} nearby PCs online"
        };
        UpdateSelectedPeerCount();
    }

    private void RefreshBanner()
    {
        LocalDeviceSummary =
            $"Visible as \"{_coordinator.Identity.DeviceName}\" • TCP {_coordinator.ActiveTransferPort} • UDP {_coordinator.ActiveDiscoveryPort}";
        RefreshPeerCounts();
    }

    private void UpdateStagedSummary()
    {
        HasStagedItems = StagedItems.Count > 0;
        if (!HasStagedItems)
        {
            StagedSummary = "Drop files or folders here, or use Add Files / Add Folder.";
            CanSendToSelectedPeers = false;
            return;
        }

        int files = StagedItems.Count(i => !i.IsDirectory);
        int folders = StagedItems.Count(i => i.IsDirectory);
        StagedSummary = $"Ready to send: {files} file(s), {folders} folder(s). Pick a nearby device below.";
        UpdateSelectedPeerCount();
    }
}
