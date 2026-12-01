using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskHub.Core.Input;
using DeskHub.Core.Profiles;
using DeskHub.Services;

namespace DeskHub;

public partial class MainWindow
{
    private Button? _recordingHotkeyButton;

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

    // ======================== AUTO-PROFILES SHELL WIRING ======================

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
                ProfilesPage.UpdateView();
            }
        });
    }

    private void UpdateProfilesPage()
    {
        var active = ((App)Application.Current).Profiles.ActiveProfile;
        NavProfilesDot.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.UpdateView();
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
