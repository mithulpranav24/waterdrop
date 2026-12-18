using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WaterDrop.App.ViewModels;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WaterDrop.App.Views;

/// <summary>
/// Application settings, updates, GitHub links, and network diagnostics page.
/// </summary>
public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    public static string FormatDeviceId(string deviceId) => $"Device ID: {deviceId}";

    private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        FolderPicker picker = new();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        picker.FileTypeFilter.Add("*");

        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ViewModel.DefaultSaveFolder = folder.Path;
        }
    }
}
