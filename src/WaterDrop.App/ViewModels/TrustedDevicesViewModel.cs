using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WaterDrop.App.Services;

namespace WaterDrop.App.ViewModels;

/// <summary>
/// ViewModel for managing trusted devices and auto-accept toggles.
/// </summary>
public sealed partial class TrustedDevicesViewModel : ObservableObject
{
    private readonly WaterDropCoordinator _coordinator;

    public TrustedDevicesViewModel(WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.TrustedDevices.CollectionChanged += (_, _) =>
            HasNoTrustedDevices = _coordinator.TrustedDevices.Count == 0;
        HasNoTrustedDevices = _coordinator.TrustedDevices.Count == 0;
    }

    [ObservableProperty]
    public partial bool HasNoTrustedDevices { get; set; } = true;

    public ObservableCollection<TrustedDeviceItemViewModel> TrustedDevices => _coordinator.TrustedDevices;
}
