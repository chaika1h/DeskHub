using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskHub.Core.Input;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class SettingsPageView : UserControl
{
    private AppSettings? _settings;
    private DeviceManager? _devices;
    private IPageHost? _host;
    private Button? _recordingHotkeyButton;
    private bool _updating;

    public SettingsPageView()
    {
        InitializeComponent();
        PageUiHelpers.IgnoreMouseWheelWhenClosed(ThemeCombo, LanguageCombo, TrayPinCombo, AudioLowBatteryCombo);
    }

    internal void Initialize(AppSettings settings, DeviceManager devices, IPageHost host)
    {
        _settings = settings;
        _devices = devices;
        _host = host;
    }

    internal void LoadSettingsControls()
    {
        if (_settings is null) return;
        _updating = true;
        NotifyCheck.IsChecked = _settings.NotifyOnLowBattery;
        OsdCheck.IsChecked = _settings.ShowDpiOsd;
        AncOsdCheck.IsChecked = _settings.ShowAncOsd;
        ConnectOsdCheck.IsChecked = _settings.ShowConnectOsd;
        LeftClickFlyoutCheck.IsChecked = _settings.LeftClickOpensFlyout;
        AutoUpdateCheck.IsChecked = _settings.AutoCheckUpdates;
        try
        {
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupCheck.IsEnabled = false;
        }
        _updating = false;
        UpdateHotkeyButtons();
    }

    internal void PopulateChoices()
    {
        if (_settings is null) return;
        _updating = true;
        try
        {
            var themes = new List<Choice<AppTheme>>
            {
                new(AppTheme.System, Loc.T("UseSystemSetting")),
                new(AppTheme.Light, Loc.T("Light")),
                new(AppTheme.Dark, Loc.T("Dark")),
            };
            ThemeCombo.ItemsSource = themes;
            ThemeCombo.SelectedItem = themes.First(t => t.Value == _settings.Theme);

            var languages = new List<Choice<AppLanguage>>
            {
                new(AppLanguage.System, Loc.T("UseSystemSetting")),
                new(AppLanguage.English, "English"),
                new(AppLanguage.Turkish, "Türkçe"),
            };
            LanguageCombo.ItemsSource = languages;
            LanguageCombo.SelectedItem = languages.First(l => l.Value == _settings.Language);

            var audioLow = PageUiHelpers.LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
            AudioLowBatteryCombo.ItemsSource = audioLow;
            AudioLowBatteryCombo.SelectedItem = audioLow.FirstOrDefault(c => c.Value == _settings.AudioLowBatteryPercent) ?? audioLow[3];
        }
        finally
        {
            _updating = false;
        }

        PopulateTrayPinChoices();
    }

    internal void PopulateTrayPinChoices()
    {
        if (_settings is null || _devices is null) return;
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            var pins = new List<Choice<string?>>
            {
                new(null, Loc.T("TrayPinNone")),
                new(AppSettings.LowestBatteryPinId, Loc.T("TrayPinLowest")),
            };
            foreach (var d in _devices.Devices)
            {
                pins.Add(new(d.Id, d.DisplayName));
            }
            TrayPinCombo.ItemsSource = pins;
            TrayPinCombo.SelectedItem = pins.FirstOrDefault(p => string.Equals(p.Value, _settings.TrayPinnedDeviceId, StringComparison.Ordinal))
                ?? pins[0];
        }
        finally
        {
            _updating = wasUpdating;
        }
    }

    internal void UpdateInstallCard()
    {
        InstallCard.Visibility = Installer.IsRunningInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallTitle.Text = Loc.T(Installer.IsInstalled ? "UpdateTitle" : "InstallTitle");
        InstallButton.Content = Loc.T(Installer.IsInstalled ? "UpdateButton" : "InstallButton");
    }

    internal void SetUpdateState(UpdateRelease? available)
    {
        VersionText.Text = $"DeskHub · {Loc.F("CurrentVersion", UpdateService.CurrentVersionString)}";
        if (available is not null)
        {
            UpdateStatusText.Text = Loc.F("UpdateAvailable", available.TagName);
            UpdateActionButton.Content = Loc.T("DownloadUpdate");
            UpdateActionButton.IsEnabled = true;
        }
        else
        {
            UpdateStatusText.Text = Loc.T("UpToDate");
            UpdateActionButton.Content = Loc.T("CheckForUpdates");
            UpdateActionButton.IsEnabled = true;
        }
    }

    internal void SetUpdateDownloading(string? label)
    {
        UpdateActionButton.IsEnabled = false;
        if (label is not null)
        {
            UpdateActionButton.Content = label;
        }
    }

    internal void SetUpdateChecking()
    {
        UpdateActionButton.IsEnabled = false;
        UpdateStatusText.Text = Loc.T("CheckingUpdates");
    }

    internal void UpdateHotkeyButtons()
    {
        if (_settings is null) return;
        SetHotkeyButtonLabel(AncHotkeyBtn, AncHotkeyClearBtn, _settings.EffectiveAncHotkey);
        SetHotkeyButtonLabel(GamingHotkeyBtn, GamingHotkeyClearBtn, _settings.EffectiveGamingHotkey);
        SetHotkeyButtonLabel(FlyoutHotkeyBtn, FlyoutHotkeyClearBtn, _settings.EffectiveFlyoutHotkey);
    }

    private void SetHotkeyButtonLabel(Button btn, Button clearBtn, HotkeyBinding binding)
    {
        if (ReferenceEquals(_recordingHotkeyButton, btn))
        {
            btn.Content = Loc.T("HotkeyRecording");
        }
        else
        {
            btn.Content = binding.IsValid ? binding.DisplayText : Loc.T("HotkeyUnbound");
        }
        clearBtn.IsEnabled = binding.IsValid;
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        ((App)Application.Current).InstallAndRelaunch();
        InstallButton.IsEnabled = true;
    }

    private async void UpdateAction_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not null)
        {
            await _host.DownloadAndApplyUpdateAsync();
        }
    }

    private void AutoUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.AutoCheckUpdates = AutoUpdateCheck.IsChecked == true;
        _settings.Save();
    }

    private void DebugLog_Click(object sender, RoutedEventArgs e) => ShowDebugLogPreviewDialog();

    internal void ShowDebugLogPreviewDialog()
    {
        if (_settings is null || _devices is null) return;
        var dialog = new Window
        {
            Title = Loc.T("DebugLog"),
            Owner = Window.GetWindow(this),
            Width = 680,
            Height = 490,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResize,
        };
        dialog.SetResourceReference(BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var subtitle = new TextBlock
        {
            Text = Loc.T("DebugLogHint"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetRow(subtitle, 0);
        root.Children.Add(subtitle);

        var previewBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10, 8, 10, 8),
        };
        Grid.SetRow(previewBox, 1);
        root.Children.Add(previewBox);

        var rawPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 12) };
        var rawCheck = new CheckBox
        {
            Content = Loc.T("IncludeRawFrames"),
            IsChecked = false,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var rawWarning = new TextBlock
        {
            Text = Loc.T("IncludeRawFramesWarning"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 3, 0, 0),
        };
        rawWarning.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        rawPanel.Children.Add(rawCheck);
        rawPanel.Children.Add(rawWarning);
        Grid.SetRow(rawPanel, 2);
        root.Children.Add(rawPanel);

        void RefreshPreview() =>
            previewBox.Text = DeviceLog.BuildDiagnosticReport(_settings, _devices.Devices, rawCheck.IsChecked == true);

        rawCheck.Checked += (_, _) => RefreshPreview();
        rawCheck.Unchecked += (_, _) => RefreshPreview();
        RefreshPreview();

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var copyBtn = new Button
        {
            Content = Loc.T("CopyToClipboard"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(previewBox.Text);
                _host?.ShowBannerMessage(Loc.T("CopiedDebugLog"), PageMessageKind.Success);
            }
            catch (Exception ex)
            {
                _host?.ShowBannerMessage(ex.Message, PageMessageKind.Warning);
            }
        };
        var closeBtn = new Button
        {
            Content = Loc.T("Close"),
            Padding = new Thickness(14, 6, 14, 6),
            IsCancel = true,
        };
        closeBtn.Click += (_, _) => dialog.Close();

        btnRow.Children.Add(copyBtn);
        btnRow.Children.Add(closeBtn);
        Grid.SetRow(btnRow, 3);
        root.Children.Add(btnRow);

        dialog.Content = root;
        dialog.ShowDialog();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _settings is null || ThemeCombo.SelectedItem is not Choice<AppTheme> choice) return;
        _settings.Theme = choice.Value;
        _settings.Save();
        ThemeManager.Apply(choice.Value);
        _host?.RefreshDeviceTiles();
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _settings is null || LanguageCombo.SelectedItem is not Choice<AppLanguage> choice || choice.Value == _settings.Language) return;
        _settings.Language = choice.Value;
        _settings.Save();
        Dispatcher.BeginInvoke(() => Loc.Apply(choice.Value));
    }

    private void TrayPinCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _settings is null || TrayPinCombo.SelectedItem is not Choice<string?> choice) return;
        _settings.TrayPinnedDeviceId = choice.Value;
        _settings.TrayPinnedDevice = TrayPinnedDevice.None;
        _settings.Save();
        _ = ((App)Application.Current).ApplySettingsAsync();
    }

    private void LeftClickFlyoutCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.LeftClickOpensFlyout = LeftClickFlyoutCheck.IsChecked == true;
        _settings.Save();
    }

    private void NotifyCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.NotifyOnLowBattery = NotifyCheck.IsChecked == true;
        _settings.Save();
    }

    private void AudioLowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _settings is null || AudioLowBatteryCombo.SelectedItem is not Choice<int> choice) return;
        _settings.AudioLowBatteryPercent = choice.Value;
        _settings.Save();
        _ = ((App)Application.Current).ApplySettingsAsync();
        _host?.RefreshAllViews();
    }

    private void OsdCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.ShowDpiOsd = OsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void AncOsdCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.ShowAncOsd = AncOsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void ConnectOsdCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.ShowConnectOsd = ConnectOsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void OpenEventLog_Click(object sender, RoutedEventArgs e) =>
        OpenLogFile(HidEventListener.LogPath, "NoEventsYet");

    private void OpenDeviceLog_Click(object sender, RoutedEventArgs e) =>
        OpenLogFile(DeviceLog.FilePath, "NoDeviceLogYet");

    private void OpenLogFile(string path, string missingKey)
    {
        if (!System.IO.File.Exists(path))
        {
            _host?.ShowBannerMessage(Loc.T(missingKey), PageMessageKind.Warning);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
    }

    private void StartupCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupRegistration.Set(StartupCheck.IsChecked == true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            _host?.ShowBannerMessage(Loc.F("StartupFailed", ex.Message), PageMessageKind.Error);
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
    }

    private void HotkeyRecord_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _recordingHotkeyButton = btn;
        UpdateHotkeyButtons();
        btn.Focus();
    }

    private void HotkeyRecord_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_recordingHotkeyButton, sender))
        {
            _recordingHotkeyButton = null;
            UpdateHotkeyButtons();
        }
    }

    private void HotkeyRecord_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(_recordingHotkeyButton, sender) || sender is not Button btn)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _recordingHotkeyButton = null;
            UpdateHotkeyButtons();
            return;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (HotkeyBinding.IsModifierKey(vk))
        {
            return;
        }

        uint mods = 0;
        var kb = Keyboard.Modifiers;
        if ((kb & ModifierKeys.Control) != 0) mods |= HotkeyBinding.ModControl;
        if ((kb & ModifierKeys.Alt) != 0) mods |= HotkeyBinding.ModAlt;
        if ((kb & ModifierKeys.Shift) != 0) mods |= HotkeyBinding.ModShift;
        if ((kb & ModifierKeys.Windows) != 0) mods |= HotkeyBinding.ModWin;

        var binding = new HotkeyBinding(mods, vk);
        if (!binding.IsValid)
        {
            return;
        }

        AssignHotkey(btn, binding);
        _recordingHotkeyButton = null;
        UpdateHotkeyButtons();
    }

    private void HotkeyClear_Click(object sender, RoutedEventArgs e)
    {
        Button? target = ReferenceEquals(sender, AncHotkeyClearBtn) ? AncHotkeyBtn
            : ReferenceEquals(sender, GamingHotkeyClearBtn) ? GamingHotkeyBtn
            : ReferenceEquals(sender, FlyoutHotkeyClearBtn) ? FlyoutHotkeyBtn
            : null;
        if (target is null) return;

        _recordingHotkeyButton = null;
        AssignHotkey(target, HotkeyBinding.Empty);
        UpdateHotkeyButtons();
    }

    private async void AssignHotkey(Button btn, HotkeyBinding binding)
    {
        if (_settings is null) return;
        if (ReferenceEquals(btn, AncHotkeyBtn))
        {
            _settings.AncCycleHotkey = binding;
            _settings.AncHotkeyEnabled = binding.IsValid;
        }
        else if (ReferenceEquals(btn, GamingHotkeyBtn))
        {
            _settings.GamingModeHotkey = binding;
        }
        else if (ReferenceEquals(btn, FlyoutHotkeyBtn))
        {
            _settings.FlyoutToggleHotkey = binding;
        }

        _settings.Save();
        var status = await ((App)Application.Current).ApplySettingsAsync();
        var ok = ReferenceEquals(btn, AncHotkeyBtn) ? status.AncOk
            : ReferenceEquals(btn, GamingHotkeyBtn) ? status.GamingOk
            : status.FlyoutOk;

        if (!ok && binding.IsValid)
        {
            _host?.ShowBannerMessage(Loc.T("HotkeyConflict"), PageMessageKind.Warning);
        }
    }
}
