using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using DeskHub.Core.Devices;
using DeskHub.Core.Input;
using DeskHub.Core.Logitech;
using DeskHub.Core.Profiles;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

public partial class MainWindow
{
    private Button? _recordingHotkeyButton;
    private string? _editingProfileId;
    private string? _logiLoadedDeviceId;

    private LogitechMouseService? ActiveLogitechService =>
        ActiveDevice?.Kind == DeviceKind.LogitechMouse ? ActiveDevice.Logitech : null;

    private async void ConnectActiveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            await ConnectActiveDeviceCoreAsync(btn);
        }
    }

    private async Task ConnectActiveDeviceCoreAsync(Button btn)
    {
        if (ActiveDevice is not { } dev) return;
        btn.IsEnabled = false;
        btn.Content = Loc.T("Connecting");
        try
        {
            var ok = await dev.ConnectAsync();
            if (!ok)
            {
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Warning);
            }
        }
        finally
        {
            btn.Content = Loc.T("Connect");
            btn.IsEnabled = true;
        }
    }

    // ======================== LOGITECH HID++ 2.0 PAGE =========================

    private void UpdateLogitechView(DeskDevice dev)
    {
        var svc = dev.Logitech;
        if (svc is null) return;

        var connected = svc.Connected;
        var snap = svc.Snapshot;

        LogiHeaderName.Text = dev.DisplayName;
        LogiStatusText.Text = connected ? Loc.T("Connected") : svc.Status;
        LogiConnectionInfoText.Text = dev.Config.HidppDeviceIndex == HidppReport.DirectDeviceIndex
            ? Loc.T("LogitechWired")
            : Loc.F("LogitechSlot", dev.Config.HidppDeviceIndex);
        ApplyHeaderArt(LogiHeaderImage, dev, connected, LogiHeaderFallback);

        var bat = dev.SummaryBatteryPercent;
        LogiBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        LogiBatteryText.Opacity = bat is not null ? (connected ? 1.0 : 0.55) : 0.45;
        LogiChargingText.Visibility = connected && svc.IsCharging ? Visibility.Visible : Visibility.Collapsed;
        AnimateBar(LogiBatteryBar, bat ?? 0);
        SetBarBrush(LogiBatteryBar, bat, _settings.LogitechLowBatteryPercent, connected);

        LogiOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        LogiOnboardNote.Visibility = connected && snap?.IsOnboardMode == true ? Visibility.Visible : Visibility.Collapsed;
        LogiControlsPanel.IsEnabled = connected;

        var curDpi = snap?.CurrentDpi;
        LogiCurrentDpiText.Text = curDpi is { } d ? $"{d} DPI" : "— DPI";

        // Rebuild clickable DPI stage pills
        LogiStagePillsPanel.Children.Clear();
        var stages = svc.DpiStages;
        var activeStage = svc.ActiveStageIndex;
        for (var i = 0; i < stages.Count; i++)
        {
            var stageIdx = i + 1;
            var dpiVal = stages[i];
            var isActive = stageIdx == activeStage;

            var pill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1),
            };
            var lbl = new TextBlock
            {
                Text = $"{dpiVal}",
                FontSize = 12.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            };
            if (isActive)
            {
                pill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
                pill.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            }
            else
            {
                pill.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
                pill.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
            pill.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (!await svc.SelectStageAsync(stageIdx, showOsd: false))
                {
                    ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
                }
            };
            pill.Child = lbl;
            LogiStagePillsPanel.Children.Add(pill);
        }

        if (!string.Equals(_logiLoadedDeviceId, dev.Id, StringComparison.Ordinal) || !LogiStagesEditBox.IsFocused)
        {
            _logiLoadedDeviceId = dev.Id;
            LogiStagesEditBox.Text = string.Join(", ", stages);
        }

        _updating = true;
        try
        {
            var supportedRates = snap?.SupportedPollingRatesHz is { Count: > 0 } rates
                ? rates
                : new[] { 125, 250, 500, 1000 };
            var rateChoices = supportedRates.Select(hz => new Choice<int>(hz, $"{hz} Hz")).ToList();
            LogiPollingCombo.ItemsSource = rateChoices;
            LogiPollingCombo.SelectedItem = rateChoices.FirstOrDefault(c => c.Value == snap?.PollingRateHz);
            LogiPollingRow.Visibility = snap is null || snap.SupportedPollingRatesHz.Count > 0 || snap.PollingRateHz is not null
                ? Visibility.Visible : Visibility.Collapsed;

            var lowChoices = LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
            LogiLowBatteryCombo.ItemsSource = lowChoices;
            LogiLowBatteryCombo.SelectedItem = lowChoices.FirstOrDefault(c => c.Value == _settings.LogitechLowBatteryPercent)
                ?? lowChoices[2];
        }
        finally
        {
            _updating = false;
        }
    }

    private async void RefreshLogitech_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveLogitechService is { } svc)
        {
            await svc.RefreshAllAsync();
        }
    }

    private void LogiSaveStages_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveLogitechService is not { } svc) return;

        var parsed = LogiStagesEditBox.Text
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim(), out var v) ? v : 0)
            .Where(v => v >= 50)
            .Take(5)
            .ToList();

        if (parsed.Count == 0)
        {
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Warning);
            return;
        }

        svc.SaveDpiStages(parsed);
        ShowMessage(Loc.T("ProfileSaved"), MessageKind.Success);
    }

    private async void LogiPollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ActiveLogitechService is not { } svc ||
            LogiPollingCombo.SelectedItem is not Choice<int> choice)
        {
            return;
        }
        if (!await svc.SetPollingRateAsync(choice.Value))
        {
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private void LogiLowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || LogiLowBatteryCombo.SelectedItem is not Choice<int> choice) return;
        _settings.LogitechLowBatteryPercent = choice.Value;
        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
        UpdateAllViews();
    }

    // ======================== AUTO-PROFILES PAGE ==============================

    internal void NavigateToProfiles()
    {
        SwitchPage(PageMode.Profiles, null);
        UpdateProfilesPage();
    }

    private void NavProfiles_Click(object sender, RoutedEventArgs e) => NavigateToProfiles();

    private void OnActiveProfileChanged(object? sender, AutoProfile? active)
    {
        Dispatcher.BeginInvoke(() =>
        {
            NavProfilesDot.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
            if (_currentMode == PageMode.Profiles)
            {
                UpdateProfilesPage();
            }
        });
    }

    private void UpdateProfilesPage()
    {
        var app = (App)Application.Current;
        var active = app.Profiles.ActiveProfile;

        _updating = true;
        ProfilesEnabledCheck.IsChecked = _settings.ProfilesEnabled;
        _updating = false;

        NavProfilesDot.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        if (active is not null)
        {
            ProfilesStatusSubtext.Text = $"{Loc.T("ProfileActiveBadge")} · {active.Name} ({active.ProcessName})";
            ProfilesRevertActiveBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ProfilesStatusSubtext.Text = Loc.T("ProfilesEnabledHint");
            ProfilesRevertActiveBtn.Visibility = Visibility.Collapsed;
        }

        ProfilesListPanel.Children.Clear();
        ProfilesEmptyCard.Visibility = _settings.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var profile in _settings.Profiles)
        {
            ProfilesListPanel.Children.Add(BuildProfileCard(profile, string.Equals(active?.Id, profile.Id, StringComparison.Ordinal)));
        }
    }

    private UIElement BuildProfileCard(AutoProfile profile, bool isActive)
    {
        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (isActive)
        {
            card.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = profile.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var triggerBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        triggerBadge.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        var triggerTxt = new TextBlock
        {
            Text = profile.TriggerMode == ProfileTriggerMode.WhileFocused
                ? Loc.T("TriggerWhileFocused")
                : Loc.T("TriggerWhileRunning"),
            FontSize = 10.5,
        };
        triggerTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        triggerBadge.Child = triggerTxt;
        titleRow.Children.Add(triggerBadge);

        if (isActive)
        {
            var activeBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            activeBadge.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            var activeTxt = new TextBlock
            {
                Text = Loc.T("ProfileActiveBadge"),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
            };
            activeTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            activeBadge.Child = activeTxt;
            titleRow.Children.Add(activeBadge);
        }

        left.Children.Add(titleRow);

        var summaryParts = new List<string> { profile.ProcessName };
        if (profile.MouseDpi is { } dpi and > 0) summaryParts.Add($"{dpi} DPI");
        if (profile.MousePollingHz is { } hz and > 0) summaryParts.Add($"{hz} Hz");
        if (profile.GamingLowLatency != ProfileTriState.Unchanged)
            summaryParts.Add($"{Loc.T("LowLatency")}: {(profile.GamingLowLatency == ProfileTriState.On ? Loc.T("On") : Loc.T("Off"))}");
        if (profile.NoiseControl != ProfileNoiseAction.Unchanged)
        {
            summaryParts.Add(profile.NoiseControl switch
            {
                ProfileNoiseAction.Anc => Loc.T("AncOn"),
                ProfileNoiseAction.Transparency => Loc.T("AncTransparency"),
                _ => Loc.T("AncOff"),
            });
        }
        if (!string.IsNullOrWhiteSpace(profile.AudioOutputName))
            summaryParts.Add(profile.AudioOutputName);

        var sub = new TextBlock
        {
            Text = string.Join(" · ", summaryParts),
            FontSize = 11.5,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        left.Children.Add(sub);

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var editBtn = new Button { Content = Loc.T("EditProfile"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        editBtn.Click += (_, _) => OpenProfileEditor(profile);
        right.Children.Add(editBtn);

        var dupBtn = new Button { Content = Loc.T("Duplicate"), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 6, 0) };
        dupBtn.Click += (_, _) =>
        {
            var copy = profile.Clone(newId: true);
            copy.Name = $"{profile.Name} (2)";
            _settings.Profiles.Add(copy);
            _settings.Save();
            ((App)Application.Current).ApplySettingsChanged();
            UpdateProfilesPage();
        };
        right.Children.Add(dupBtn);

        var delBtn = new Button { Content = Loc.T("Delete"), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 10, 0) };
        delBtn.Click += (_, _) =>
        {
            _settings.Profiles.RemoveAll(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            _settings.Save();
            ((App)Application.Current).ApplySettingsChanged();
            UpdateProfilesPage();
        };
        right.Children.Add(delBtn);

        var toggle = new CheckBox
        {
            Style = (Style)FindResource("FluentToggle"),
            IsChecked = profile.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.Click += (_, _) =>
        {
            profile.Enabled = toggle.IsChecked == true;
            _settings.Save();
            ((App)Application.Current).ApplySettingsChanged();
            UpdateProfilesPage();
        };
        right.Children.Add(toggle);

        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        card.Child = grid;
        return card;
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e) => OpenProfileEditor(null);

    private void OpenProfileEditor(AutoProfile? existing)
    {
        _editingProfileId = existing?.Id;
        ProfileEditorHeading.Text = existing is null ? Loc.T("NewProfile") : Loc.T("EditProfile");

        _updating = true;
        try
        {
            ProfNameBox.Text = existing?.Name ?? string.Empty;
            ProfProcessBox.Text = existing?.ProcessName ?? string.Empty;
            ProfDpiBox.Text = existing?.MouseDpi is { } d and > 0 ? d.ToString() : string.Empty;

            var runningApps = AutoProfileService.ListRunningWindowedApps();
            ProfRunningAppCombo.ItemsSource = runningApps;
            ProfRunningAppCombo.SelectedItem = null;

            var triggers = new List<Choice<ProfileTriggerMode>>
            {
                new(ProfileTriggerMode.WhileRunning, $"{Loc.T("TriggerWhileRunning")} — {Loc.T("TriggerWhileRunningHint")}"),
                new(ProfileTriggerMode.WhileFocused, $"{Loc.T("TriggerWhileFocused")} — {Loc.T("TriggerWhileFocusedHint")}"),
            };
            ProfTriggerCombo.ItemsSource = triggers;
            ProfTriggerCombo.SelectedItem = triggers.First(t => t.Value == (existing?.TriggerMode ?? ProfileTriggerMode.WhileRunning));

            var pollingChoices = new List<Choice<int?>>
            {
                new(null, Loc.T("ProfileUnchanged")),
                new(125, "125 Hz"),
                new(250, "250 Hz"),
                new(500, "500 Hz"),
                new(1000, "1000 Hz"),
                new(2000, "2000 Hz"),
                new(4000, "4000 Hz"),
                new(8000, "8000 Hz"),
            };
            ProfPollingCombo.ItemsSource = pollingChoices;
            ProfPollingCombo.SelectedItem = pollingChoices.FirstOrDefault(c => c.Value == existing?.MousePollingHz) ?? pollingChoices[0];

            var gamingChoices = new List<Choice<ProfileTriState>>
            {
                new(ProfileTriState.Unchanged, Loc.T("ProfileUnchanged")),
                new(ProfileTriState.On, Loc.T("On")),
                new(ProfileTriState.Off, Loc.T("Off")),
            };
            ProfGamingCombo.ItemsSource = gamingChoices;
            ProfGamingCombo.SelectedItem = gamingChoices.First(c => c.Value == (existing?.GamingLowLatency ?? ProfileTriState.Unchanged));

            var noiseChoices = new List<Choice<ProfileNoiseAction>>
            {
                new(ProfileNoiseAction.Unchanged, Loc.T("ProfileUnchanged")),
                new(ProfileNoiseAction.Anc, Loc.T("AncOn")),
                new(ProfileNoiseAction.Transparency, Loc.T("AncTransparency")),
                new(ProfileNoiseAction.Off, Loc.T("AncOff")),
            };
            ProfNoiseCombo.ItemsSource = noiseChoices;
            ProfNoiseCombo.SelectedItem = noiseChoices.First(c => c.Value == (existing?.NoiseControl ?? ProfileNoiseAction.Unchanged));

            var app = (App)Application.Current;
            var audioChoices = new List<Choice<string?>> { new(null, Loc.T("ProfileUnchanged")) };
            foreach (var ep in app.Audio.GetPlaybackDevices())
            {
                audioChoices.Add(new(ep.Id, ep.FriendlyName));
            }
            if (!string.IsNullOrWhiteSpace(existing?.AudioOutputEndpointId) &&
                !audioChoices.Any(c => string.Equals(c.Value, existing.AudioOutputEndpointId, StringComparison.OrdinalIgnoreCase)))
            {
                audioChoices.Add(new(existing.AudioOutputEndpointId, existing.AudioOutputName ?? existing.AudioOutputEndpointId));
            }
            ProfAudioCombo.ItemsSource = audioChoices;
            ProfAudioCombo.SelectedItem = audioChoices.FirstOrDefault(c =>
                string.Equals(c.Value, existing?.AudioOutputEndpointId, StringComparison.OrdinalIgnoreCase)) ?? audioChoices[0];
        }
        finally
        {
            _updating = false;
        }

        ProfileEditorCard.Visibility = Visibility.Visible;
        ProfNameBox.Focus();
    }

    private void ProfRunningAppCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ProfRunningAppCombo.SelectedItem is not RunningAppChoice app) return;
        ProfProcessBox.Text = $"{app.ProcessName}.exe";
        if (string.IsNullOrWhiteSpace(ProfNameBox.Text))
        {
            ProfNameBox.Text = app.WindowTitle.Length > 32 ? app.ProcessName : app.WindowTitle;
        }
    }

    private void ProfBrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Programs (*.exe)|*.exe",
            Title = Loc.T("TargetProcess"),
        };
        if (dialog.ShowDialog(this) != true) return;

        var fileName = System.IO.Path.GetFileName(dialog.FileName);
        ProfProcessBox.Text = fileName;
        if (string.IsNullOrWhiteSpace(ProfNameBox.Text))
        {
            ProfNameBox.Text = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
        }
    }

    private void ProfileEditorCancel_Click(object sender, RoutedEventArgs e)
    {
        ProfileEditorCard.Visibility = Visibility.Collapsed;
        _editingProfileId = null;
    }

    private void ProfileEditorSave_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfNameBox.Text.Trim();
        var proc = ProfProcessBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(proc))
        {
            ShowMessage(Loc.T("ProfileNameRequired"), MessageKind.Warning);
            return;
        }

        int? dpi = null;
        if (!string.IsNullOrWhiteSpace(ProfDpiBox.Text) && int.TryParse(ProfDpiBox.Text.Trim(), out var parsedDpi) && parsedDpi >= 50)
        {
            dpi = Math.Clamp(parsedDpi, 50, 44000);
        }

        var trigger = (ProfTriggerCombo.SelectedItem as Choice<ProfileTriggerMode>)?.Value ?? ProfileTriggerMode.WhileRunning;
        var polling = (ProfPollingCombo.SelectedItem as Choice<int?>)?.Value;
        var gaming = (ProfGamingCombo.SelectedItem as Choice<ProfileTriState>)?.Value ?? ProfileTriState.Unchanged;
        var noise = (ProfNoiseCombo.SelectedItem as Choice<ProfileNoiseAction>)?.Value ?? ProfileNoiseAction.Unchanged;
        var audioChoice = ProfAudioCombo.SelectedItem as Choice<string?>;

        var target = _editingProfileId is not null
            ? _settings.Profiles.FirstOrDefault(p => string.Equals(p.Id, _editingProfileId, StringComparison.Ordinal))
            : null;

        if (target is null)
        {
            target = new AutoProfile();
            _settings.Profiles.Add(target);
        }

        target.Name = name;
        target.ProcessName = proc;
        target.TriggerMode = trigger;
        target.MouseDpi = dpi;
        target.MousePollingHz = polling;
        target.GamingLowLatency = gaming;
        target.NoiseControl = noise;
        target.AudioOutputEndpointId = audioChoice?.Value;
        target.AudioOutputName = audioChoice?.Value is not null ? audioChoice.Label : null;

        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
        ProfileEditorCard.Visibility = Visibility.Collapsed;
        _editingProfileId = null;
        UpdateProfilesPage();
        ShowMessage(Loc.T("ProfileSaved"), MessageKind.Success);
    }

    private void ProfilesEnabledCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.ProfilesEnabled = ProfilesEnabledCheck.IsChecked == true;
        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
        UpdateProfilesPage();
    }

    private async void ProfilesRevertActive_Click(object sender, RoutedEventArgs e)
    {
        await ((App)Application.Current).Profiles.ForceRevertAsync();
        UpdateProfilesPage();
    }

    // ======================== SETTINGS: TRAY CLICK & HOTKEYS ==================

    private void LeftClickFlyoutCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.LeftClickOpensFlyout = LeftClickFlyoutCheck.IsChecked == true;
        _settings.Save();
    }

    private void UpdateHotkeyButtons()
    {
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

    private void AssignHotkey(Button btn, HotkeyBinding binding)
    {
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
        var (ancOk, gamingOk, flyoutOk) = ((App)Application.Current).ApplySettingsChanged();
        var ok = ReferenceEquals(btn, AncHotkeyBtn) ? ancOk
            : ReferenceEquals(btn, GamingHotkeyBtn) ? gamingOk
            : flyoutOk;

        if (!ok && binding.IsValid)
        {
            ShowMessage(Loc.T("HotkeyConflict"), MessageKind.Warning);
        }
    }
}
