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
    /// <summary>Collapsed for devices with no battery at all (e.g. a wired G102), instead of an empty "—" bar.</summary>
    public Visibility BatteryVis => Device.Battery is not null ? Visibility.Visible : Visibility.Collapsed;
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

    // ---- Home quick controls (driven by the device's capabilities, only while connected) ----
    // The IsChecked-style properties have no-op setters: WPF's TwoWay binding needs a setter to keep the
    // binding alive after a click, but the device stays the source of truth and the next Refresh() shows
    // what it actually reports.
    private NoiseControlMode? _noiseMode;
    private bool _gamingOn;
    public bool ShowAnc { get; private set; }
    public bool AncOn { get => _noiseMode == NoiseControlMode.Anc; set { } }
    public bool AncOffOn { get => _noiseMode == NoiseControlMode.Off; set { } }
    public bool AmbientOn { get => _noiseMode == NoiseControlMode.Ambient; set { } }
    public string AmbientLabel { get; private set; } = string.Empty;
    public bool ShowGaming { get; private set; }
    public bool GamingOn { get => _gamingOn; set { } }
    public string GamingLabel { get; private set; } = string.Empty;
    public bool ShowDpi { get; private set; }
    public System.Collections.ObjectModel.ObservableCollection<DpiStageVm> DpiStages { get; } = [];
    public bool ShowConnect { get; private set; }
    public bool IsActiveOutput { get; private set; }
    public Visibility AncVis => ShowAnc ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GamingVis => ShowGaming ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DpiVis => ShowDpi ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ConnectVis => ShowConnect ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActiveOutputVis => IsActiveOutput ? Visibility.Visible : Visibility.Collapsed;
    public Visibility QuickControlsVis =>
        ShowAnc || ShowGaming || ShowDpi || ShowConnect ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Marks this tile's headset as the current default Windows playback output (Home badge).</summary>
    public void SetActiveOutput(bool isActiveOutput)
    {
        if (IsActiveOutput == isActiveOutput) return;
        IsActiveOutput = isActiveOutput;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActiveOutput)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveOutputVis)));
    }

    private void RefreshQuickControls()
    {
        var connected = Device.Connected;

        var anc = connected ? Device.Anc : null;
        ShowAnc = anc is not null;
        _noiseMode = anc?.CurrentMode;
        AmbientLabel = anc is not null ? Loc.T(anc.AmbientLabelKey) : string.Empty;

        var gaming = connected ? Device.GamingMode : null;
        ShowGaming = gaming is not null;
        _gamingOn = gaming?.IsGamingModeEnabled == true;
        GamingLabel = gaming is not null ? Loc.T(gaming.ToggleLabelKey) : string.Empty;

        IReadOnlyList<int> stages = [];
        var activeStage = 0;
        if (connected && Device.Dpi is not null)
        {
            (stages, activeStage, _) = Device.GetQuickDpiInfo();
        }
        var shown = stages.Take(5).ToList();
        ShowDpi = shown.Count > 0;
        if (!DpiStages.Select(s => s.Dpi).SequenceEqual(shown))
        {
            DpiStages.Clear();
            for (var i = 0; i < shown.Count; i++)
            {
                DpiStages.Add(new DpiStageVm(Id, i + 1, shown[i]));
            }
        }
        foreach (var stage in DpiStages)
        {
            stage.SetActive(stage.Stage == activeStage);
        }

        ShowConnect = !connected && Device.Bluetooth is not null;
    }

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
        RefreshQuickControls();

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}

/// <summary>One DPI stage pill on a mouse's Home card.</summary>
internal sealed class DpiStageVm : INotifyPropertyChanged
{
    private bool _isActive;

    public DpiStageVm(string deviceId, int stage, int dpi)
    {
        GroupName = $"home-dpi-{deviceId}";
        Stage = stage;
        Dpi = dpi;
        Label = dpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Unique per device so each card's pills form their own radio group.</summary>
    public string GroupName { get; }
    public int Stage { get; }
    public int Dpi { get; }
    public string Label { get; }
    public bool IsActive { get => _isActive; set { } }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetActive(bool active)
    {
        _isActive = active;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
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
