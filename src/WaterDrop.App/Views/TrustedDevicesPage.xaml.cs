using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WaterDrop.App.ViewModels;

namespace WaterDrop.App.Views;

/// <summary>
/// Trusted devices management page.
/// </summary>
public sealed partial class TrustedDevicesPage : Page
{
    public TrustedDevicesPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<TrustedDevicesViewModel>();
        InitializeComponent();
    }

    public TrustedDevicesViewModel ViewModel { get; }
}
