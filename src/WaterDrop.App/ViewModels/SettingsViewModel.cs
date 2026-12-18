using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaterDrop.App.Helpers;
using WaterDrop.App.Services;
using WaterDrop.Core.Networking;
using WaterDrop.Core.Updates;

namespace WaterDrop.App.ViewModels;

/// <summary>
/// ViewModel for device identity, save folder, privacy/crash reporting, updates, about links, and diagnostics.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly WaterDropCoordinator _coordinator;
    private UpdateCheckResult? _availableUpdate;

    public SettingsViewModel(WaterDropCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.StateChanged += (_, _) =>
        {
            RefreshPortsSummary();
            SyncPreferencesFromCoordinator();
        };
        LoadFromCoordinator();
        RefreshDiagnostics();
    }

    [ObservableProperty]
    public partial string DeviceName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DefaultSaveFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DeviceIdText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VersionBanner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PortsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SaveFeedback { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool PreferMbps { get; set; }

    [ObservableProperty]
    public partial bool AutoCheckUpdates { get; set; } = true;

    [ObservableProperty]
    public partial bool AutoInstallUpdates { get; set; }

    [ObservableProperty]
    public partial string UpdateStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasUpdateStatus { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingOrInstallingUpdate { get; set; }

    [ObservableProperty]
    public partial bool CanCheckForUpdates { get; set; } = true;

    [ObservableProperty]
    public partial bool IsUpdateDownloadInProgress { get; set; }

    [ObservableProperty]
    public partial double UpdateDownloadProgress { get; set; }

    [ObservableProperty]
    public partial bool HasAvailableUpdate { get; set; }

    [ObservableProperty]
    public partial string InstallUpdateButtonText { get; set; } = "Install Update";

    [ObservableProperty]
    public partial bool HasNoAdapters { get; set; } = true;

    public ObservableCollection<AdapterInfoViewModel> Adapters { get; } = [];

    public WaterDropCoordinator Coordinator => _coordinator;

    partial void OnPreferMbpsChanged(bool value) => _coordinator.SetPreferMbps(value);

    partial void OnAutoCheckUpdatesChanged(bool value) => _coordinator.SetAutoCheckUpdates(value);

    partial void OnAutoInstallUpdatesChanged(bool value) => _coordinator.SetAutoInstallUpdates(value);

    partial void OnUpdateStatusMessageChanged(string value) => HasUpdateStatus = !string.IsNullOrWhiteSpace(value);

    partial void OnIsCheckingOrInstallingUpdateChanged(bool value) => CanCheckForUpdates = !value;

    public void LoadFromCoordinator()
    {
        DeviceName = _coordinator.Identity.DeviceName;
        DefaultSaveFolder = _coordinator.Identity.DefaultSaveFolder;
        DeviceIdText = _coordinator.Identity.DeviceId.ToString();
        VersionBanner = $"WaterDrop v{_coordinator.AppVersion} (win-x64)";
        SyncPreferencesFromCoordinator();
        RefreshPortsSummary();
    }

    [RelayCommand]
    private void SaveSettings()
    {
        if (string.IsNullOrWhiteSpace(DeviceName))
        {
            SaveFeedback = "Device name cannot be empty.";
            return;
        }

        if (string.IsNullOrWhiteSpace(DefaultSaveFolder))
        {
            SaveFeedback = "Default save folder cannot be empty.";
            return;
        }

        _coordinator.UpdateSettings(DeviceName, DefaultSaveFolder);
        LoadFromCoordinator();
        SaveFeedback = "Settings saved.";
    }

    [RelayCommand]
    private void OpenSaveFolder()
    {
        if (!string.IsNullOrWhiteSpace(DefaultSaveFolder))
        {
            Directory.CreateDirectory(DefaultSaveFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", DefaultSaveFolder) { UseShellExecute = true });
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingOrInstallingUpdate)
        {
            return;
        }

        IsCheckingOrInstallingUpdate = true;
        HasAvailableUpdate = false;
        UpdateStatusMessage = "Checking GitHub Releases...";

        try
        {
            UpdateCheckResult result = await _coordinator.CheckForUpdatesAsync();
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                UpdateStatusMessage = result.ErrorMessage;
                return;
            }

            if (!result.IsUpdateAvailable)
            {
                UpdateStatusMessage = $"You are up to date (v{result.CurrentVersion}).";
                return;
            }

            _availableUpdate = result;
            HasAvailableUpdate = !string.IsNullOrWhiteSpace(result.InstallerDownloadUrl);
            InstallUpdateButtonText = $"Download & Install v{result.LatestVersion}";
            UpdateStatusMessage = HasAvailableUpdate
                ? $"WaterDrop v{result.LatestVersion} is available."
                : $"WaterDrop v{result.LatestVersion} is available on GitHub Releases.";

            if (AutoInstallUpdates && HasAvailableUpdate)
            {
                await InstallAvailableUpdateInternalAsync();
            }
        }
        finally
        {
            IsCheckingOrInstallingUpdate = false;
        }
    }

    [RelayCommand]
    private async Task InstallAvailableUpdateAsync()
    {
        if (_availableUpdate is null || IsCheckingOrInstallingUpdate)
        {
            return;
        }

        IsCheckingOrInstallingUpdate = true;
        try
        {
            await InstallAvailableUpdateInternalAsync();
        }
        finally
        {
            IsCheckingOrInstallingUpdate = false;
        }
    }

    [RelayCommand]
    private static void OpenGitHubRepo() =>
        ShellLaunchHelper.OpenUri("https://github.com/mithulpranav24/waterdrop");

    [RelayCommand]
    private static void OpenReportIssue() =>
        ShellLaunchHelper.OpenUri("https://github.com/mithulpranav24/waterdrop/issues/new/choose");

    [RelayCommand]
    private static void OpenReleasesPage() =>
        ShellLaunchHelper.OpenUri(GitHubReleaseUpdater.ReleasesPageUrl);

    [RelayCommand]
    private static void OpenSecurityPolicy() =>
        ShellLaunchHelper.OpenUri("https://github.com/mithulpranav24/waterdrop/blob/main/SECURITY.md");

    [RelayCommand]
    private void RefreshDiagnostics()
    {
        Adapters.Clear();
        IReadOnlyList<NetworkAdapterInfo> ranked = NetworkAdapterSelector.GetEligibleAdapters();
        foreach (NetworkAdapterInfo adapter in ranked)
        {
            Adapters.Add(new AdapterInfoViewModel(adapter));
        }

        HasNoAdapters = Adapters.Count == 0;
        RefreshPortsSummary();
    }

    private async Task InstallAvailableUpdateInternalAsync()
    {
        if (_availableUpdate is null)
        {
            return;
        }

        IsUpdateDownloadInProgress = true;
        UpdateDownloadProgress = 0;
        UpdateStatusMessage = $"Downloading & verifying WaterDrop v{_availableUpdate.LatestVersion}...";

        try
        {
            Progress<double> progress = new(pct => UpdateDownloadProgress = pct);
            await _coordinator.DownloadAndInstallUpdateAsync(_availableUpdate, progress);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException)
        {
            UpdateStatusMessage = $"Update failed: {ex.Message}";
        }
        finally
        {
            IsUpdateDownloadInProgress = false;
        }
    }

    private void SyncPreferencesFromCoordinator()
    {
        PreferMbps = _coordinator.PreferMbps;
        AutoCheckUpdates = _coordinator.AutoCheckUpdates;
        AutoInstallUpdates = _coordinator.AutoInstallUpdates;
    }

    private void RefreshPortsSummary()
    {
        PortsSummary =
            $"UDP Discovery Port: {_coordinator.ActiveDiscoveryPort}  •  TCP Transfer Port: {_coordinator.ActiveTransferPort}  •  Transport: Unencrypted TCP (v1)";
    }
}
