using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaterDrop.App.Services;

namespace WaterDrop.App.ViewModels;

/// <summary>
/// ViewModel for the Transfers page showing live speed graphs, detailed telemetry, and history.
/// </summary>
public sealed partial class TransfersViewModel : ObservableObject
{
    private readonly WaterDropCoordinator _coordinator;

    public TransfersViewModel(WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.Transfers.CollectionChanged += (_, _) => HasNoTransfers = _coordinator.Transfers.Count == 0;
        _coordinator.StateChanged += (_, _) =>
        {
            if (PreferMbps != _coordinator.PreferMbps)
            {
                PreferMbps = _coordinator.PreferMbps;
            }
        };

        HasNoTransfers = _coordinator.Transfers.Count == 0;
        PreferMbps = _coordinator.PreferMbps;
    }

    [ObservableProperty]
    public partial bool HasNoTransfers { get; set; } = true;

    [ObservableProperty]
    public partial bool PreferMbps { get; set; }

    public ObservableCollection<TransferItemViewModel> Transfers => _coordinator.Transfers;

    partial void OnPreferMbpsChanged(bool value) => _coordinator.SetPreferMbps(value);

    [RelayCommand]
    private void ClearCompleted() => _coordinator.ClearCompletedTransfers();
}
