using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WaterDrop.App.ViewModels;

namespace WaterDrop.App.Views;

/// <summary>
/// Transfers progress and history page.
/// </summary>
public sealed partial class TransfersPage : Page
{
    public TransfersPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<TransfersViewModel>();
        InitializeComponent();
    }

    public TransfersViewModel ViewModel { get; }
}
