using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DeskHub.Core.Profiles;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class ProfilesPageView : UserControl
{
    private AppSettings? _settings;
    private IPageHost? _host;
    private string? _editingProfileId;
    private bool _updating;

    public ProfilesPageView()
    {
        InitializeComponent();
        PageUiHelpers.IgnoreMouseWheelWhenClosed(
            ProfRunningAppCombo, ProfTriggerCombo, ProfPollingCombo,
            ProfAudioCombo, ProfGamingCombo, ProfNoiseCombo);
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void UpdateView()
    {
        if (_settings is null) return;
        var app = (App)Application.Current;
        var active = app.Profiles.ActiveProfile;

        _updating = true;
        ProfilesEnabledCheck.IsChecked = _settings.ProfilesEnabled;
        _updating = false;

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
            if (_settings is null) return;
            var copy = profile.Clone(newId: true);
            copy.Name = $"{profile.Name} (2)";
            _settings.Profiles.Add(copy);
            _settings.Save();
            _ = ((App)Application.Current).ApplySettingsAsync();
            UpdateView();
        };
        right.Children.Add(dupBtn);

        var delBtn = new Button { Content = Loc.T("Delete"), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 10, 0) };
        delBtn.Click += (_, _) =>
        {
            if (_settings is null) return;
            _settings.Profiles.RemoveAll(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            _settings.Save();
            _ = ((App)Application.Current).ApplySettingsAsync();
            UpdateView();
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
            if (_settings is null) return;
            profile.Enabled = toggle.IsChecked == true;
            _settings.Save();
            _ = ((App)Application.Current).ApplySettingsAsync();
            UpdateView();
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
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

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
        if (_settings is null) return;
        var name = ProfNameBox.Text.Trim();
        var proc = ProfProcessBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(proc))
        {
            _host?.ShowBannerMessage(Loc.T("ProfileNameRequired"), PageMessageKind.Warning);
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
        _ = ((App)Application.Current).ApplySettingsAsync();
        ProfileEditorCard.Visibility = Visibility.Collapsed;
        _editingProfileId = null;
        UpdateView();
        _host?.ShowBannerMessage(Loc.T("ProfileSaved"), PageMessageKind.Success);
    }

    private void ProfilesEnabledCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        _settings.ProfilesEnabled = ProfilesEnabledCheck.IsChecked == true;
        _settings.Save();
        _ = ((App)Application.Current).ApplySettingsAsync();
        UpdateView();
    }

    private async void ProfilesRevertActive_Click(object sender, RoutedEventArgs e)
    {
        await ((App)Application.Current).Profiles.ForceRevertAsync();
        UpdateView();
    }
}
