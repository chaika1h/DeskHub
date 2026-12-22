using System.Text.Json.Nodes;
using DeskHub.Core.Devices;
using DeskHub.Services;

namespace DeskHub;

/// <summary>A place in the main window.</summary>
internal enum HubPage
{
    Home,
    Device,
    AddDevice,
    Settings,
}

/// <summary>Which global hotkeys Windows accepted. A refused one is in use by another app.</summary>
internal sealed record HotkeyStatus(bool AncOk, bool GamingOk, bool FlyoutOk)
{
    public static readonly HotkeyStatus AllOk = new(true, true, true);
}

/// <summary>What the window process can ask of the tray process, which owns the devices and the settings file.</summary>
internal interface ITrayProcess
{
    UpdateRelease? AvailableUpdate { get; }
    event EventHandler? Changed;

    /// <summary>Returns all settings. From then on, both processes send each other what they change.</summary>
    Task<JsonObject> GetSettingsAsync();

    /// <summary>Call when the window process can show things.</summary>
    void WindowReady();

    void SaveSettings(JsonObject changes);
    Task<HotkeyStatus> ApplySettingsAsync();
    Task RefreshAllDevicesAsync();
    Task<UpdateRelease?> CheckForUpdateAsync();
    void ShowNoiseControlOsd(string name, NoiseControlChange change);

    /// <summary>Exits DeskHub: first the window process, then the tray process.</summary>
    void Exit();
}

/// <summary>What the tray process can ask of the window process.</summary>
internal interface IWindowProcess
{
    Task OpenWindowAsync(HubPage page, string? deviceId);

    /// <summary>Shows or hides the quick controls next to a screen position (physical pixels).</summary>
    Task ToggleQuickPanelAsync(int x, int y);

    void SettingsChanged(JsonObject changes);
    void RefreshTheme();
    void Exit();
}

/// <summary>Names under which the processes offer each other their objects.</summary>
internal static class LinkTargets
{
    public const string Tray = "tray";
    public const string Window = "window";
    public const string Profiles = "profiles";
}
