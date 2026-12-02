using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using DeskHub.Core.Devices;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

/// <summary>Live view-model for one device shown in the dynamic Sidebar and Home Bento grid.</summary>
internal sealed class DeviceTileVm : INotifyPropertyChanged
{
    public DeviceTileVm(DeskDevice device)
    {
        Device = device;
        Refresh(isActive: false, sidebarExpanded: true);
    }

    public DeskDevice Device { get; }
    public string Id => Device.Id;
    public DeviceKind Kind => Device.Kind;

    public Visibility RazerIconVis => Kind is DeviceKind.RazerMouse or DeviceKind.LogitechMouse ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NothingIconVis =>
        Kind == DeviceKind.NothingAudio || (Kind == DeviceKind.SoundcoreAudio && Device.SoundcoreSpec?.IsEarbuds != true)
            ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BudsIconVis =>
        Kind == DeviceKind.SamsungBuds || (Kind == DeviceKind.SoundcoreAudio && Device.SoundcoreSpec?.IsEarbuds == true)
            ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GenericIconVis => Kind == DeviceKind.GenericBluetooth ? Visibility.Visible : Visibility.Collapsed;

    public string DisplayName { get; private set; } = string.Empty;
    public string StatusText { get; private set; } = string.Empty;
    public string MetaText { get; private set; } = " ";
    public string BatteryDisplayText { get; private set; } = "—";
    public string SidebarBatteryText { get; private set; } = string.Empty;
    public bool IsConnected { get; private set; }
    public bool IsCharging { get; private set; }
    public Visibility ChargingVis => IsCharging ? Visibility.Visible : Visibility.Collapsed;
    public bool IsActive { get; private set; }
    public string? ActiveTag => IsActive ? "Active" : null;
    public Visibility ActiveIndicatorVis => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SidebarLabelVis { get; private set; } = Visibility.Visible;
    public ImageSource? Artwork { get; private set; }
    public Visibility HasArtworkVis => Artwork is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoArtworkVis => Artwork is null ? Visibility.Visible : Visibility.Collapsed;
    public double ArtOpacity => IsConnected ? 1.0 : 0.48;
    public double GlowOpacity => IsConnected ? 0.24 : 0.0;
    public double BatteryBarValue { get; private set; }
    public Brush BatteryBarBrush { get; private set; } = Brushes.DodgerBlue;

    // ---- Editable Home Bento ----
    public bool IsHiddenOnHome { get; private set; }
    public double HomeCardContentOpacity => IsHiddenOnHome ? 0.45 : 1.0;
    public Visibility HiddenOnHomeBadgeVis => IsHiddenOnHome ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Eye when shown on Home, crossed-out eye when hidden (Segoe Fluent Icons View / Hide).</summary>
    public string HomeVisibilityGlyph => IsHiddenOnHome ? "" : "";
    public string HomeVisibilityTooltip { get; private set; } = string.Empty;
    public bool CanMoveEarlier { get; private set; }
    public bool CanMoveLater { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Records this tile's position in the device list so Home edit mode can disable moves at the ends.</summary>
    public void SetListPosition(int index, int count)
    {
        CanMoveEarlier = index > 0;
        CanMoveLater = index >= 0 && index < count - 1;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanMoveEarlier)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanMoveLater)));
    }

    public void Refresh(bool isActive, bool sidebarExpanded)
    {
        IsHiddenOnHome = Device.HiddenOnHome;
        HomeVisibilityTooltip = Loc.T(IsHiddenOnHome ? "ShowOnHome" : "HideFromHome");
        DisplayName = Device.DisplayName;
        StatusText = Device.StatusText;
        MetaText = Device.MetaText;
        BatteryDisplayText = Device.BatteryDisplayText;
        SidebarBatteryText = Device.SidebarBatteryText;
        IsConnected = Device.Connected;
        IsCharging = Device.IsChargingAny;
        IsActive = isActive;
        SidebarLabelVis = sidebarExpanded ? Visibility.Visible : Visibility.Collapsed;
        Artwork = Device.GetArtwork(Device.Connected);

        var pct = Device.SummaryBatteryPercent;
        BatteryBarValue = pct ?? 0;
        var warn = Device.LowBatteryThreshold;
        var brushKey = !Device.Connected || pct is not { } p ? "AccentFillColorDefaultBrush"
            : p <= warn ? "SystemFillColorCriticalBrush"
            : p <= warn + 10 ? "SystemFillColorCautionBrush"
            : "AccentFillColorDefaultBrush";
        BatteryBarBrush = Application.Current?.TryFindResource(brushKey) as Brush ?? Brushes.DodgerBlue;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}

/// <summary>View-model for one row in the Add Device scanner page.</summary>
internal sealed class DiscoveredDeviceVm
{
    public DiscoveredDeviceVm(DiscoveredDevice source)
    {
        Source = source;
        string? cachedRazer = null;
        if (source.Kind == DeviceKind.RazerMouse && source.UsbPid != 0)
        {
            cachedRazer = RazerArtService.GetCachedFileName(source.UsbPid);
            if (cachedRazer is null)
            {
                _ = RazerArtService.EnsureCachedAsync(source.UsbPid);
            }
        }
        Artwork = DeviceArt.TryGet(source.BuiltInArtKey, cachedRazer, active: true);
    }

    public DiscoveredDevice Source { get; }
    public string Id => Source.Id;
    public string Name => Source.Name;
    public bool AlreadyAdded => Source.AlreadyAdded;
    public bool CanAdd => !Source.AlreadyAdded;
    public ImageSource? Artwork { get; }
    public Visibility HasArtworkVis => Artwork is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoArtworkVis => Artwork is null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RazerIconVis => Source.Kind is DeviceKind.RazerMouse or DeviceKind.LogitechMouse ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NothingIconVis => Source.Kind == DeviceKind.NothingAudio ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BudsIconVis => Source.Kind == DeviceKind.SamsungBuds ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GenericIconVis => Source.Kind == DeviceKind.GenericBluetooth ? Visibility.Visible : Visibility.Collapsed;

    public string DriverLabel => Source.Kind switch
    {
        DeviceKind.RazerMouse => Loc.T("DriverRazer"),
        DeviceKind.LogitechMouse => Loc.T("DriverLogitech"),
        DeviceKind.NothingAudio => Loc.T("DriverNothing"),
        DeviceKind.SamsungBuds => Loc.T("DriverSamsung"),
        DeviceKind.SoundcoreAudio => Loc.T("DriverSoundcore"),
        _ => Loc.T("DriverGenericBt"),
    };

    public string Subtitle
    {
        get
        {
            var status = Source.Connected ? Loc.T("Connected") : Loc.T("Disconnected");
            if (Source.Kind == DeviceKind.GenericBluetooth && Source.BluetoothAddress != 0)
            {
                return $"{BluetoothRfcomm.FormatAddress(Source.BluetoothAddress)} · {status}";
            }
            return $"{DriverLabel} · {status}";
        }
    }

    public string CapabilityBadge => Source.IsFullControl ? Loc.T("FullControlsBadge") : Loc.T("BasicBtBadge");
    public string ActionLabel => Source.AlreadyAdded ? Loc.T("AddedBadge") : Loc.T("AddButton");
}
