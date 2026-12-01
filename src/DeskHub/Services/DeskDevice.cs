using System.Windows.Media;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;

namespace DeskHub.Services;

/// <summary>One live managed peripheral instance in DeskHub.</summary>
internal sealed class DeskDevice : IDisposable
{
    private readonly AppSettings _settings;
    private readonly HidEventListener? _hidEvents;
    private readonly DispatcherTimer? _hidEventsRestart;
    private bool _disposed;

    public DeskDevice(SavedDevice config, AppSettings settings)
    {
        Config = config;
        _settings = settings;

        switch (config.Kind)
        {
            case DeviceKind.RazerMouse:
            {
                RazerSpec = DeviceCatalog.FindRazerByModelIdOrPid(config.ModelId, config.UsbPid);
                Mouse = new MouseService(settings, RazerSpec.ProductId);
                Mouse.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                Mouse.DpiChanged += (_, dpi) => DpiChanged?.Invoke(this, dpi);
                Mouse.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
                    Loc.T("LowBatteryTitle"),
                    Loc.F("DeviceLowBatteryText", DisplayName, pct)));

                _hidEvents = new HidEventListener(RazerSpec.ProductId);
                _hidEvents.ReportReceived += _ => Mouse.OnDeviceEvent();
                _hidEventsRestart = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _hidEventsRestart.Tick += (_, _) =>
                {
                    _hidEventsRestart.Stop();
                    _hidEvents.Restart();
                };
                Mouse.Reconnected += (_, _) => _hidEvents.Restart();
                break;
            }

            case DeviceKind.LogitechMouse:
            {
                LogitechSpec = DeviceCatalog.FindLogitechModel(config.ModelId);
                Logitech = new LogitechMouseService(config, settings);
                Logitech.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                Logitech.DpiChanged += (_, dpi) => DpiChanged?.Invoke(this, dpi);
                Logitech.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
                    Loc.T("LowBatteryTitle"),
                    Loc.F("DeviceLowBatteryText", DisplayName, pct)));
                Logitech.ModelDetected += (_, spec) =>
                {
                    LogitechSpec = spec;
                    LogitechModelDetected?.Invoke(this, spec);
                };
                break;
            }

            case DeviceKind.NothingAudio:
            {
                NothingSpec = DeviceCatalog.FindNothingModel(config.ModelId);
                Nothing = new CmfHeadphoneService(settings, config.BluetoothAddress, DisplayName);
                Nothing.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                Nothing.AncChangedByDevice += (_, mode) => NothingAncChanged?.Invoke(this, mode);
                Nothing.HeadsetConnected += (_, pct) =>
                {
                    var text = pct is { } p ? $"{DisplayName} · {Loc.Percent(p)}" : DisplayName;
                    ConnectedToastRequested?.Invoke(this, ("\uE7F6", text));
                };
                Nothing.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
                    Loc.T("HeadphoneLowBatteryTitle"),
                    Loc.F("DeviceLowBatteryText", DisplayName, pct)));
                break;
            }

            case DeviceKind.SamsungBuds:
            {
                SamsungSpec = DeviceCatalog.FindSamsungModel(config.ModelId);
                Buds = new GalaxyBudsService(settings, config.BluetoothAddress, DisplayName);
                Buds.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                Buds.NoiseModeChangedByDevice += (_, mode) => BudsNoiseChanged?.Invoke(this, mode);
                Buds.BudsConnected += (_, state) =>
                {
                    var parts = new List<string>();
                    if (state.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                    if (state.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                    var text = parts.Count > 0 ? $"{DisplayName} · {string.Join(" · ", parts)}" : DisplayName;
                    ConnectedToastRequested?.Invoke(this, ("\uE95B", text));
                };
                Buds.LowBattery += (_, info) => LowBatteryNotification?.Invoke(this, (
                    Loc.T("BudsLowBatteryTitle"),
                    Loc.F("BudsLowBatteryText", $"{DisplayName} ({info.Side})", info.Percent)));
                break;
            }

            case DeviceKind.SoundcoreAudio:
            {
                SoundcoreSpec = DeviceCatalog.FindSoundcoreModel(config.ModelId);
                Soundcore = new SoundcoreService(settings, config.BluetoothAddress, SoundcoreSpec, DisplayName);
                Soundcore.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                Soundcore.ModelAutoDetected += (_, model) =>
                {
                    SoundcoreSpec = model;
                    SoundcoreModelDetected?.Invoke(this, model);
                };
                Soundcore.AmbientChangedByDevice += (_, mode) => SoundcoreAmbientChanged?.Invoke(this, mode);
                Soundcore.DeviceConnected += (_, state) =>
                {
                    string text;
                    if (state.Model.IsEarbuds)
                    {
                        var parts = new List<string>();
                        if (state.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                        if (state.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                        text = parts.Count > 0 ? $"{DisplayName} · {string.Join(" · ", parts)}" : DisplayName;
                    }
                    else
                    {
                        text = state.BatterySingle is { } p ? $"{DisplayName} · {Loc.Percent(p)}" : DisplayName;
                    }
                    ConnectedToastRequested?.Invoke(this, (state.Model.IsEarbuds ? "\uE95B" : "\uE7F6", text));
                };
                Soundcore.LowBattery += (_, info) => LowBatteryNotification?.Invoke(this, (
                    SoundcoreSpec.IsEarbuds ? Loc.T("BudsLowBatteryTitle") : Loc.T("HeadphoneLowBatteryTitle"),
                    info.Side is { } side
                        ? Loc.F("BudsLowBatteryText", $"{DisplayName} ({side})", info.Percent)
                        : Loc.F("DeviceLowBatteryText", DisplayName, info.Percent)));
                break;
            }

            default:
            {
                GenericBt = new GenericBluetoothService(settings, config.BluetoothAddress, DisplayName);
                GenericBt.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                GenericBt.DeviceConnected += (_, pct) =>
                {
                    var text = pct is { } p ? $"{DisplayName} · {Loc.Percent(p)}" : DisplayName;
                    ConnectedToastRequested?.Invoke(this, ("\uE702", text));
                };
                GenericBt.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
                    Loc.T("HeadphoneLowBatteryTitle"),
                    Loc.F("DeviceLowBatteryText", DisplayName, pct)));
                break;
            }
        }
    }

    public SavedDevice Config { get; }
    public string Id => Config.Id;
    public DeviceKind Kind => Config.Kind;
    public string ModelId => Config.ModelId;
    public string DisplayName => string.IsNullOrWhiteSpace(Config.DisplayName) ? DefaultModelName : Config.DisplayName;
    public string? CustomArtFile => Config.CustomArtFile;
    public bool IsMouse => Kind is DeviceKind.RazerMouse or DeviceKind.LogitechMouse;
    public bool IsBluetoothAudio => Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds or DeviceKind.SoundcoreAudio or DeviceKind.GenericBluetooth;

    public RazerMouseSpec? RazerSpec { get; }
    public LogitechMouseSpec? LogitechSpec { get; private set; }
    public NothingAudioSpec? NothingSpec { get; }
    public SamsungBudsSpec? SamsungSpec { get; }
    public SoundcoreModelProfile? SoundcoreSpec { get; private set; }

    public MouseService? Mouse { get; }
    public LogitechMouseService? Logitech { get; }
    public CmfHeadphoneService? Nothing { get; }
    public GalaxyBudsService? Buds { get; }
    public SoundcoreService? Soundcore { get; }
    public GenericBluetoothService? GenericBt { get; }

    public string DefaultModelName => Kind switch
    {
        DeviceKind.RazerMouse => RazerSpec?.DefaultName ?? "Razer Mouse",
        DeviceKind.LogitechMouse => LogitechSpec?.DefaultName ?? "Logitech Mouse",
        DeviceKind.NothingAudio => NothingSpec?.DefaultName ?? "Nothing Audio",
        DeviceKind.SamsungBuds => SamsungSpec?.DefaultName ?? "Galaxy Buds",
        DeviceKind.SoundcoreAudio => SoundcoreSpec?.DefaultName ?? "Soundcore Audio",
        _ => "Bluetooth Device",
    };

    public bool IsVerified => Kind switch
    {
        DeviceKind.RazerMouse => RazerSpec?.IsVerified ?? false,
        DeviceKind.LogitechMouse => LogitechSpec?.IsVerified ?? false,
        DeviceKind.NothingAudio => NothingSpec?.IsVerified ?? false,
        DeviceKind.SamsungBuds => SamsungSpec?.IsVerified ?? false,
        DeviceKind.SoundcoreAudio => SoundcoreSpec?.IsVerified ?? false,
        DeviceKind.GenericBluetooth => true,
        _ => false,
    };

    public string SafeModelName => Kind switch
    {
        DeviceKind.RazerMouse => RazerSpec?.DefaultName ?? "Razer Mouse",
        DeviceKind.LogitechMouse => LogitechSpec?.DefaultName ?? "Logitech Mouse",
        DeviceKind.NothingAudio => NothingSpec?.DefaultName ?? "Nothing Audio",
        DeviceKind.SamsungBuds => SamsungSpec?.DefaultName ?? "Galaxy Buds",
        DeviceKind.SoundcoreAudio => SoundcoreSpec?.DefaultName ?? "Soundcore Audio",
        _ => "Bluetooth Device",
    };

    public string? BuiltInArtKey => Kind switch
    {
        DeviceKind.RazerMouse => RazerSpec?.BuiltInArtKey,
        DeviceKind.LogitechMouse => LogitechSpec?.BuiltInArtKey,
        DeviceKind.NothingAudio => NothingSpec?.BuiltInArtKey,
        DeviceKind.SamsungBuds => SamsungSpec?.BuiltInArtKey,
        DeviceKind.SoundcoreAudio => SoundcoreSpec?.ArtKey,
        _ => null,
    };

    public bool Connected => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.Connected,
        DeviceKind.LogitechMouse => Logitech!.Connected,
        DeviceKind.NothingAudio => Nothing!.Connected,
        DeviceKind.SamsungBuds => Buds!.Connected,
        DeviceKind.SoundcoreAudio => Soundcore!.Connected,
        _ => GenericBt!.Connected,
    };

    public string StatusText => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.Connected ? Loc.T("Connected") : Mouse.Status,
        DeviceKind.LogitechMouse => Logitech!.Connected ? Loc.T("Connected") : Logitech.Status,
        DeviceKind.NothingAudio => Nothing!.StatusText,
        DeviceKind.SamsungBuds => Buds!.StatusText,
        DeviceKind.SoundcoreAudio => Soundcore!.StatusText,
        _ => GenericBt!.StatusText,
    };

    public string MetaText => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.Connected && Mouse.Snapshot?.CurrentDpi is { } dpi ? $"{StageRow.Format(dpi)} DPI" : " ",
        DeviceKind.LogitechMouse => Logitech!.Connected && Logitech.Snapshot?.CurrentDpi is { } ldpi ? $"{ldpi} DPI" : " ",
        DeviceKind.NothingAudio => Nothing!.Connected && Nothing.State.AncMode is { } anc ? Loc.NothingAncName(anc) : " ",
        DeviceKind.SamsungBuds => Buds!.Connected && Buds.State.NoiseMode is { } nm ? Loc.BudsNoiseName(nm) : " ",
        DeviceKind.SoundcoreAudio => Soundcore!.Connected && Soundcore.State.AmbientMode is { } sm ? Loc.SoundcoreAmbientName(sm) : " ",
        _ => Connected ? Loc.T("GenericBluetooth") : " ",
    };

    public int? SummaryBatteryPercent => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.Connected ? Mouse.Battery : (Mouse.ReceiverPresent ? Mouse.Battery : null),
        DeviceKind.LogitechMouse => Logitech!.Connected ? Logitech.Battery : (Logitech.ReceiverPresent ? Logitech.Battery : null),
        DeviceKind.NothingAudio => Nothing!.Connected ? Nothing.State.BatteryPercent : null,
        DeviceKind.SamsungBuds => Buds!.Connected ? Buds.State.LowestBudBattery : null,
        DeviceKind.SoundcoreAudio => Soundcore!.Connected ? Soundcore.State.SummaryBatteryPercent : null,
        _ => GenericBt!.Connected ? GenericBt.BatteryPercent : null,
    };

    public int LowBatteryThreshold => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.Snapshot?.LowBatteryPercent ?? 10,
        DeviceKind.LogitechMouse => _settings.LogitechLowBatteryPercent,
        _ => _settings.AudioLowBatteryPercent,
    };

    public bool IsBatteryStale =>
        (Kind == DeviceKind.RazerMouse && !Mouse!.Connected && SummaryBatteryPercent is not null) ||
        (Kind == DeviceKind.LogitechMouse && !Logitech!.Connected && SummaryBatteryPercent is not null);

    public bool IsLowBattery
    {
        get
        {
            if (Kind == DeviceKind.LogitechMouse && Logitech!.IsCharging)
            {
                return false;
            }
            if (Kind == DeviceKind.SamsungBuds)
            {
                if (!Buds!.Connected) return false;
                var s = Buds.State;
                var t = _settings.AudioLowBatteryPercent;
                return (s.BatteryLeft is { } l && !s.IsLeftCharging && l <= t) ||
                       (s.BatteryRight is { } r && !s.IsRightCharging && r <= t);
            }
            if (Kind == DeviceKind.SoundcoreAudio)
            {
                if (!Soundcore!.Connected) return false;
                var s = Soundcore.State;
                var t = _settings.AudioLowBatteryPercent;
                if (s.Model.IsEarbuds)
                {
                    return (s.BatteryLeft is { } l && !s.IsChargingLeft && l <= t) ||
                           (s.BatteryRight is { } r && !s.IsChargingRight && r <= t);
                }
                return s.BatterySingle is { } p && !s.IsChargingSingle && p <= t;
            }
            if (Kind == DeviceKind.NothingAudio && Nothing!.State.IsCharging)
            {
                return false;
            }
            return SummaryBatteryPercent is { } pct && pct <= LowBatteryThreshold;
        }
    }

    public string BatteryDisplayText
    {
        get
        {
            if (Kind == DeviceKind.SamsungBuds)
            {
                var bs = Buds!.State;
                if (!Buds.Connected || (bs.BatteryLeft is null && bs.BatteryRight is null))
                {
                    return "—";
                }
                var parts = new List<string>();
                if (bs.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (bs.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                return string.Join(" · ", parts);
            }
            if (Kind == DeviceKind.SoundcoreAudio && SoundcoreSpec?.IsEarbuds == true)
            {
                var ss = Soundcore!.State;
                if (!Soundcore.Connected || (ss.BatteryLeft is null && ss.BatteryRight is null))
                {
                    return "—";
                }
                var parts = new List<string>();
                if (ss.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (ss.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                return string.Join(" · ", parts);
            }
            return SummaryBatteryPercent is { } pct ? Loc.Percent(pct) : "—";
        }
    }

    public string SidebarBatteryText => SummaryBatteryPercent is { } pct ? Loc.Percent(pct) : string.Empty;

    public string TraySummaryLine
    {
        get
        {
            switch (Kind)
            {
                case DeviceKind.RazerMouse:
                {
                    var live = Mouse!.Connected ? Mouse.Battery : null;
                    var shown = SummaryBatteryPercent;
                    return live is { } l
                        ? $"{DisplayName} · {Loc.Percent(l)}"
                        : shown is { } s
                            ? $"{DisplayName} · {Loc.Percent(s)} ({Loc.T("Disconnected")})"
                            : $"{DisplayName} · {Mouse.Status}";
                }
                case DeviceKind.LogitechMouse:
                {
                    var live = Logitech!.Connected ? Logitech.Battery : null;
                    var shown = SummaryBatteryPercent;
                    return live is { } l
                        ? $"{DisplayName} · {Loc.Percent(l)}"
                        : shown is { } s
                            ? $"{DisplayName} · {Loc.Percent(s)} ({Loc.T("Disconnected")})"
                            : $"{DisplayName} · {Logitech.Status}";
                }
                case DeviceKind.SamsungBuds:
                {
                    if (!Buds!.Connected)
                    {
                        return $"{DisplayName} · {Buds.StatusText}";
                    }
                    var bs = Buds.State;
                    var parts = new List<string>();
                    if (bs.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                    if (bs.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                    if (bs.BatteryCase is { } c) parts.Add($"{Loc.T("CaseBattery")} {Loc.Percent(c)}");
                    return parts.Count > 0
                        ? $"{DisplayName} · {string.Join(" · ", parts)}"
                        : $"{DisplayName} · {Loc.T("Connected")}";
                }
                case DeviceKind.SoundcoreAudio when SoundcoreSpec?.IsEarbuds == true:
                {
                    if (!Soundcore!.Connected)
                    {
                        return $"{DisplayName} · {Soundcore.StatusText}";
                    }
                    var ss = Soundcore.State;
                    var parts = new List<string>();
                    if (ss.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                    if (ss.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                    if (ss.BatteryCase is { } c) parts.Add($"{Loc.T("CaseBattery")} {Loc.Percent(c)}");
                    return parts.Count > 0
                        ? $"{DisplayName} · {string.Join(" · ", parts)}"
                        : $"{DisplayName} · {Loc.T("Connected")}";
                }
                default:
                {
                    if (!Connected)
                    {
                        return $"{DisplayName} · {StatusText}";
                    }
                    return SummaryBatteryPercent is { } p
                        ? $"{DisplayName} · {Loc.Percent(p)}"
                        : $"{DisplayName} · {Loc.T("Connected")}";
                }
            }
        }
    }

    public string? TrayTooltipLine
    {
        get
        {
            if (Kind == DeviceKind.SamsungBuds)
            {
                var bs = Buds!.State;
                if (!Buds.Connected || (bs.BatteryLeft is null && bs.BatteryRight is null))
                {
                    return null;
                }
                var parts = new List<string>();
                if (bs.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (bs.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                return $"{DisplayName}: {string.Join(" ", parts)}";
            }
            if (Kind == DeviceKind.SoundcoreAudio && SoundcoreSpec?.IsEarbuds == true)
            {
                var ss = Soundcore!.State;
                if (!Soundcore.Connected || (ss.BatteryLeft is null && ss.BatteryRight is null))
                {
                    return null;
                }
                var parts = new List<string>();
                if (ss.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (ss.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                return $"{DisplayName}: {string.Join(" ", parts)}";
            }
            return SummaryBatteryPercent is { } p ? $"{DisplayName}: {Loc.Percent(p)}" : null;
        }
    }

    public bool SupportsAncCycle =>
        Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds ||
        (Kind == DeviceKind.SoundcoreAudio && SoundcoreSpec?.SupportsNoiseControl == true);

    public bool SupportsGamingToggle =>
        Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds ||
        (Kind == DeviceKind.SoundcoreAudio && SoundcoreSpec?.SupportsGamingMode == true);

    public bool SupportsDisconnect =>
        Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds or DeviceKind.SoundcoreAudio or DeviceKind.GenericBluetooth;

    public string BluetoothAddressFormatted => Config.BluetoothAddress != 0
        ? BluetoothRfcomm.FormatAddress(Config.BluetoothAddress)
        : "—";

    public ImageSource? GetArtwork(bool active)
    {
        var customOrCached = !string.IsNullOrWhiteSpace(CustomArtFile)
            ? CustomArtFile
            : Kind == DeviceKind.RazerMouse && RazerSpec is not null
                ? RazerArtService.GetCachedFileName(RazerSpec.ProductId)
                : null;
        return DeviceArt.TryGet(BuiltInArtKey, customOrCached, active);
    }

    public void SetSoundcoreModel(SoundcoreModelProfile model)
    {
        if (Kind != DeviceKind.SoundcoreAudio) return;
        SoundcoreSpec = model;
        Config.ModelId = model.ModelId;
        Soundcore?.ApplyManualModel(model);
    }

    /// <summary>Returns clickable DPI stage list, active 1-based stage, and polling rate for Razer or Logitech mice.</summary>
    public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo()
    {
        if (Kind == DeviceKind.RazerMouse && Mouse?.Snapshot is { } rSnap)
        {
            var stages = rSnap.DpiStages?.Stages.Select(s => s.X).ToList() ?? [];
            return (stages, rSnap.DpiStages?.ActiveStage ?? 0, rSnap.PollingRateHz);
        }
        if (Kind == DeviceKind.LogitechMouse && Logitech is not null)
        {
            return (Logitech.DpiStages, Logitech.ActiveStageIndex, Logitech.Snapshot?.PollingRateHz);
        }
        return ([], 0, null);
    }

    public async Task<bool> SelectDpiStageAsync(int oneBasedStage, bool showOsd = true)
    {
        if (Kind == DeviceKind.RazerMouse && Mouse?.Snapshot?.DpiStages is { } rStages)
        {
            if (oneBasedStage < 1 || oneBasedStage > rStages.Stages.Count) return false;
            var err = await Mouse.SetDpiStagesAsync(rStages with { ActiveStage = oneBasedStage });
            if (err is null && showOsd)
            {
                DpiChanged?.Invoke(this, new DpiChange(rStages.Stages[oneBasedStage - 1], oneBasedStage, rStages.Stages.Count));
            }
            return err is null;
        }
        if (Kind == DeviceKind.LogitechMouse && Logitech is not null)
        {
            return await Logitech.SelectStageAsync(oneBasedStage, showOsd);
        }
        return false;
    }

    public async Task<bool> SetDpiDirectAsync(int dpi)
    {
        if (Kind == DeviceKind.RazerMouse && Mouse?.Snapshot?.DpiStages is { } rStages)
        {
            for (var i = 0; i < rStages.Stages.Count; i++)
            {
                if (rStages.Stages[i].X == dpi && rStages.Stages[i].Y == dpi)
                {
                    return await Mouse.SetDpiStagesAsync(rStages with { ActiveStage = i + 1 }) is null;
                }
            }
            var list = rStages.Stages.ToList();
            var activeIdx = Math.Clamp(rStages.ActiveStage - 1, 0, Math.Max(0, list.Count - 1));
            if (list.Count > 0)
            {
                list[activeIdx] = new DpiStage(dpi, dpi);
                return await Mouse.SetDpiStagesAsync(new DpiStages(activeIdx + 1, list)) is null;
            }
            return false;
        }
        if (Kind == DeviceKind.LogitechMouse && Logitech is not null)
        {
            return await Logitech.SetDpiAsync(dpi, showOsd: false);
        }
        return false;
    }

    public async Task<bool> SetPollingRateAsync(int hz)
    {
        if (Kind == DeviceKind.RazerMouse && Mouse is not null)
        {
            return await Mouse.SetPollingRateAsync(hz) is null;
        }
        if (Kind == DeviceKind.LogitechMouse && Logitech is not null)
        {
            return await Logitech.SetPollingRateAsync(hz);
        }
        return false;
    }

    public event EventHandler? Changed;
    public event EventHandler<DpiChange>? DpiChanged;
    public event EventHandler<NothingAncMode>? NothingAncChanged;
    public event EventHandler<BudsNoiseMode>? BudsNoiseChanged;
    public event EventHandler<SoundcoreAmbientMode>? SoundcoreAmbientChanged;
    public event EventHandler<SoundcoreModelProfile>? SoundcoreModelDetected;
    public event EventHandler<LogitechMouseSpec>? LogitechModelDetected;
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public void Start()
    {
        if (Kind == DeviceKind.RazerMouse && RazerSpec is not null)
        {
            _ = RazerArtService.EnsureCachedAsync(RazerSpec.ProductId);
        }
        Mouse?.Start();
        Logitech?.Start();
        _hidEvents?.Restart();
        Nothing?.Start();
        Buds?.Start();
        Soundcore?.Start();
        GenericBt?.Start();
    }

    public void OnDevicesChanged()
    {
        Mouse?.OnDevicesChanged();
        Logitech?.OnDevicesChanged();
        if (_hidEventsRestart is not null)
        {
            _hidEventsRestart.Stop();
            _hidEventsRestart.Start();
        }
        Nothing?.OnDevicesChanged();
        Buds?.OnDevicesChanged();
        Soundcore?.OnDevicesChanged();
        GenericBt?.OnDevicesChanged();
    }

    public void OnResumed()
    {
        Mouse?.OnResumed();
        Logitech?.OnResumed();
        if (_hidEventsRestart is not null)
        {
            _hidEventsRestart.Stop();
            _hidEventsRestart.Start();
        }
        Nothing?.OnResumed();
        Buds?.OnResumed();
        Soundcore?.OnResumed();
        GenericBt?.OnResumed();
    }

    public void SetFastPolling(bool fast)
    {
        Mouse?.SetFastPolling(fast);
        Logitech?.SetFastPolling(fast);
    }

    public void RequestQuickSync()
    {
        Nothing?.RequestQuickSync();
        Buds?.RequestQuickSync();
        Soundcore?.RequestQuickSync();
    }

    public Task RefreshAsync() => Kind switch
    {
        DeviceKind.RazerMouse => Mouse!.RefreshBatteryAsync(),
        DeviceKind.LogitechMouse => Logitech!.RefreshBatteryAndDpiAsync(),
        DeviceKind.NothingAudio => Nothing!.RefreshAsync(),
        DeviceKind.SamsungBuds => Buds!.RefreshAsync(),
        DeviceKind.SoundcoreAudio => Soundcore!.RefreshAsync(),
        _ => GenericBt!.RefreshAsync(),
    };

    public async Task<bool> ConnectAsync()
    {
        if (!SupportsDisconnect || Config.BluetoothAddress == 0)
        {
            return false;
        }
        var addr = Config.BluetoothAddress;
        var ok = await Task.Run(() => BluetoothRfcomm.TryConnectDevice(addr));
        if (ok)
        {
            OnDevicesChanged();
            await Task.Delay(900);
            await RefreshAsync();
        }
        return ok;
    }

    public Task<bool> DisconnectAsync() => Kind switch
    {
        DeviceKind.NothingAudio => Nothing!.DisconnectAsync(),
        DeviceKind.SamsungBuds => Buds!.DisconnectAsync(),
        DeviceKind.SoundcoreAudio => Soundcore!.DisconnectAsync(),
        DeviceKind.GenericBluetooth => GenericBt!.DisconnectAsync(),
        _ => Task.FromResult(false),
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hidEventsRestart?.Stop();
        _hidEvents?.Dispose();
        Mouse?.Dispose();
        Logitech?.Dispose();
        Nothing?.Dispose();
        Buds?.Dispose();
        Soundcore?.Dispose();
        GenericBt?.Dispose();
    }
}
