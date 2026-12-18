using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WaterDrop.App.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WaterDrop.App.Views;

/// <summary>
/// Send &amp; Nearby workspace with inline device cards and live incoming transfer progress.
/// </summary>
public sealed partial class NearbyPage : Page
{
    public NearbyPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<NearbyViewModel>();
        InitializeComponent();
    }

    public NearbyViewModel ViewModel { get; }

    public static bool HasStatus(string message) => !string.IsNullOrWhiteSpace(message);

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        ViewModel.AddPaths(items.Select(i => i.Path));
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        FileOpenPicker picker = new();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        picker.FileTypeFilter.Add("*");

        IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
        {
            ViewModel.AddPaths(files.Select(f => f.Path));
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        FolderPicker picker = new();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        picker.FileTypeFilter.Add("*");

        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ViewModel.AddPaths([folder.Path]);
        }
    }

    private void RemoveStagedItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: StagedItemViewModel item })
        {
            ViewModel.RemoveStagedItemCommand.Execute(item);
        }
    }

    private void PeerSelection_Changed(object sender, RoutedEventArgs e) => ViewModel.UpdateSelectedPeerCount();

    private void SendToPeer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PeerItemViewModel peer })
        {
            ViewModel.SendToPeerCommand.Execute(peer);
        }
    }

    private void DismissIncoming_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TransferItemViewModel item })
        {
            ViewModel.DismissIncomingCommand.Execute(item);
        }
    }

    private void StatusInfoBar_CloseButtonClick(InfoBar sender, object args) =>
        ViewModel.DismissStatusCommand.Execute(null);
}
