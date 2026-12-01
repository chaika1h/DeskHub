using System.Windows.Controls;

namespace DeskHub.Pages;

internal enum PageMessageKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Narrow shell-host contract implemented by <see cref="MainWindow"/> so extracted page
/// <c>UserControl</c>s trigger navigation, status banners, and global actions without coupling to MainWindow.
/// </summary>
internal interface IPageHost
{
    string? ActiveDeviceId { get; }
    void NavigateToHome();
    void NavigateToDevice(string deviceId);
    void NavigateToAddDevice();
    void NavigateToProfiles();
    void NavigateToSettings();
    void ShowBannerMessage(string text, PageMessageKind kind, bool autoHide = true);
    void ClearWarningBanner();
    void OpenCustomizeDeviceMenu(Button anchor);
    void RefreshAllViews();
    void RefreshDeviceTiles();
    Task ConnectActiveDeviceAsync(Button button);
    Task RefreshAllAsync();
    Task DownloadAndApplyUpdateAsync();
}
