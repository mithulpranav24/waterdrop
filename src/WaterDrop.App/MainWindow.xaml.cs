using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WaterDrop.App.Helpers;
using WaterDrop.App.Services;
using WaterDrop.App.Views;
using WaterDrop.Core.Transfer;
using WaterDrop.Core.Updates;
using Windows.Graphics;

namespace WaterDrop.App;

/// <summary>
/// Main application window hosting navigation, active transfer badges, incoming prompts, and startup checks.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly WaterDropCoordinator _coordinator;
    private Task _dialogQueue = Task.CompletedTask;
    private UpdateCheckResult? _pendingUpdate;
    private bool _startupChecksStarted;

    public MainWindow(WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        InitializeComponent();

        Title = "WaterDrop";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1080, 740));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "WaterDrop.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        _coordinator.ApprovalPromptAsync = PromptIncomingOfferAsync;
        _coordinator.StateChanged += OnCoordinatorStateChanged;

        RootNav.Loaded += OnRootLoaded;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_startupChecksStarted)
        {
            return;
        }

        _startupChecksStarted = true;

        if (_coordinator.AutoCheckUpdates)
        {
            await CheckStartupUpdatesAsync();
        }
    }

    private async Task CheckStartupUpdatesAsync()
    {
        UpdateCheckResult result = await _coordinator.CheckForUpdatesAsync();
        if (!result.IsUpdateAvailable)
        {
            return;
        }

        _pendingUpdate = result;

        if (_coordinator.AutoInstallUpdates && !string.IsNullOrWhiteSpace(result.InstallerDownloadUrl))
        {
            UpdateInfoBar.Title = $"Updating to WaterDrop v{result.LatestVersion}";
            UpdateInfoBar.Message = "Downloading and verifying update integrity...";
            UpdateActionButton.IsEnabled = false;
            UpdateInfoBar.IsOpen = true;

            try
            {
                Progress<double> progress = new(pct =>
                    UpdateInfoBar.Message = $"Downloading WaterDrop v{result.LatestVersion}... {pct:0}%");
                await _coordinator.DownloadAndInstallUpdateAsync(result, progress);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException)
            {
                UpdateInfoBar.Severity = InfoBarSeverity.Warning;
                UpdateInfoBar.Message = $"Auto-update failed: {ex.Message}";
                UpdateActionButton.Content = "View Release";
                UpdateActionButton.IsEnabled = true;
            }

            return;
        }

        UpdateInfoBar.Title = $"WaterDrop v{result.LatestVersion} available";
        UpdateInfoBar.Message = !string.IsNullOrWhiteSpace(result.InstallerDownloadUrl)
            ? "A newer release is ready to download and verify."
            : "A newer release is available on GitHub Releases.";
        UpdateActionButton.Content = !string.IsNullOrWhiteSpace(result.InstallerDownloadUrl)
            ? "Update Now"
            : "View Release";
        UpdateInfoBar.IsOpen = true;
    }

    private async void UpdateActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_pendingUpdate.InstallerDownloadUrl) ||
            string.IsNullOrWhiteSpace(_pendingUpdate.ChecksumsDownloadUrl))
        {
            ShellLaunchHelper.OpenUri(_pendingUpdate.ReleasePageUrl ?? GitHubReleaseUpdater.ReleasesPageUrl);
            return;
        }

        UpdateActionButton.IsEnabled = false;
        UpdateInfoBar.Message = $"Downloading & verifying WaterDrop v{_pendingUpdate.LatestVersion}...";

        try
        {
            Progress<double> progress = new(pct =>
                UpdateInfoBar.Message = $"Downloading WaterDrop v{_pendingUpdate.LatestVersion}... {pct:0}%");
            await _coordinator.DownloadAndInstallUpdateAsync(_pendingUpdate, progress);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException)
        {
            UpdateInfoBar.Severity = InfoBarSeverity.Warning;
            UpdateInfoBar.Message = $"Update failed: {ex.Message}";
            UpdateActionButton.Content = "Open Releases";
            _pendingUpdate = _pendingUpdate with { InstallerDownloadUrl = null };
            UpdateActionButton.IsEnabled = true;
        }
    }

    private void OnCoordinatorStateChanged(object? sender, EventArgs e)
    {
        int activeCount = _coordinator.GetActiveTransferCount();
        TransfersBadge.Value = activeCount;
        TransfersBadge.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(_coordinator.StartupWarning))
        {
            StartupWarningBar.Message = _coordinator.StartupWarning;
            StartupWarningBar.IsOpen = true;
        }
    }

    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag)
        {
            return;
        }

        Type pageType = tag switch
        {
            "nearby" => typeof(NearbyPage),
            "transfers" => typeof(TransfersPage),
            "trusted" => typeof(TrustedDevicesPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(NearbyPage)
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private async Task<IncomingOfferResolution> PromptIncomingOfferAsync(TransferOffer offer)
    {
        Task previous = _dialogQueue;
        TaskCompletionSource turnComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogQueue = turnComplete.Task;

        await previous;
        try
        {
            if (Content?.XamlRoot is null)
            {
                return new IncomingOfferResolution(false, false, "Application window is not ready.");
            }

            string previewList = offer.PreviewNames.Count > 0
                ? string.Join(", ", offer.PreviewNames.Take(4))
                : "Items";

            if (offer.PreviewNames.Count > 4)
            {
                previewList += $" (+{offer.PreviewNames.Count - 4} more)";
            }

            string shortSenderId = offer.SenderDeviceId.ToString("N")[..8].ToUpperInvariant();
            bool alreadyTrusted = _coordinator.IsDeviceTrusted(offer.SenderDeviceId);

            CheckBox trustCheckBox = new()
            {
                Content = alreadyTrusted
                    ? $"Enable auto-accept for future transfers from {offer.SenderDeviceName}"
                    : $"Trust {offer.SenderDeviceName} and auto-accept future transfers",
                IsChecked = false
            };

            StackPanel body = new()
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{offer.SenderDeviceName} ({shortSenderId}) wants to send you files.",
                        TextWrapping = TextWrapping.Wrap,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = $"Items: {offer.TotalFiles} file(s), {offer.TotalDirectories} folder(s) • Total size: {ByteSizeFormatter.FormatBytes(offer.TotalBytes)}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = $"Contents: {previewList}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = $"Save to: {_coordinator.Identity.DefaultSaveFolder}",
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            };

            if (alreadyTrusted)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "This device is in Trusted Devices with auto-accept disabled.",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.75
                });
            }

            body.Children.Add(trustCheckBox);

            ContentDialog dialog = new()
            {
                XamlRoot = Content.XamlRoot,
                Title = "Incoming WaterDrop Transfer",
                Content = body,
                PrimaryButtonText = "Accept",
                CloseButtonText = "Decline",
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult result = await dialog.ShowAsync();
            bool accepted = result == ContentDialogResult.Primary;
            return new IncomingOfferResolution(accepted, accepted && trustCheckBox.IsChecked == true);
        }
        finally
        {
            turnComplete.TrySetResult();
        }
    }
}
