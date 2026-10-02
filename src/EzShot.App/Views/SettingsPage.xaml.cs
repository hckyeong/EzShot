using EzShot.App.Services;
using EzShot.Core.Recording;
using EzShot.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly StartupRegistrationService _startupRegistration = AppServices.StartupRegistration;
    private readonly WindowsPrintScreenShortcutService _printScreenShortcut = new();
    private AppSettings _settings;
    private bool _isLoading;
    private bool _isSavingStartup;

    public SettingsPage()
    {
        InitializeComponent();
        _settings = AppServices.CurrentSettings;
        LoadSettingsToControls();
    }

    // 중첩된 컨트롤 갱신 중에도 토글 이벤트로 설정이나 등록값을 쓰지 않습니다.
    private void LoadSettingsToControls()
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            SelectFrameRate(_settings.RecordingFrameRate);
            SelectRecordingQualityProfile(_settings.RecordingQualityProfile);
            IncludeSystemAudioToggleSwitch.IsOn = _settings.IncludeSystemAudio;
            StartWithWindowsToggleSwitch.IsOn = _settings.StartWithWindows;
            RefreshHotkeyButtons();
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    private async void RecordingFrameRateComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        if (RecordingFrameRateComboBox.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Content?.ToString(), out var frameRate)
            && frameRate > 0)
        {
            await SaveSettingsAsync(_settings with { RecordingFrameRate = frameRate });
        }
    }

    private async void RecordingQualityProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        if (RecordingQualityProfileComboBox.SelectedItem is ComboBoxItem item
            && item.Tag is string tag
            && TryParseRecordingQualityProfile(tag, out var profile))
        {
            await SaveSettingsAsync(_settings with { RecordingQualityProfile = profile });
        }
    }

    private async void IncludeSystemAudioToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        var includeSystemAudio = IncludeSystemAudioToggleSwitch.IsOn;
        await SaveSettingsAsync(_settings with { IncludeSystemAudio = includeSystemAudio });
    }

    // 등록·삭제 검증과 설정 저장이 끝날 때까지 중복 입력을 막고 결과를 토글 옆에 표시합니다.
    private async void StartWithWindowsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSavingStartup)
        {
            return;
        }

        var startWithWindows = StartWithWindowsToggleSwitch.IsOn;
        _isSavingStartup = true;
        SettingsContentScrollViewer.IsEnabled = false;

        try
        {
            var updatedSettings = _settings with { StartWithWindows = startWithWindows };
            await _startupRegistration.SetRegisteredAsync(startWithWindows,
                () => AppServices.SaveSettingsAsync(updatedSettings));
            _settings = updatedSettings;
            StartupRegistrationStatusText.Text = startWithWindows
                ? $"등록 완료: {Environment.ProcessPath}"
                : "Windows 시작프로그램 등록을 해제했습니다.";
        }
        catch (Exception ex)
        {
            LoadSettingsToControls();
            StartupRegistrationStatusText.Text = $"시작프로그램 설정에 실패했습니다. {ex.Message}";
        }
        finally
        {
            SettingsContentScrollViewer.IsEnabled = true;
            _isSavingStartup = false;
        }
    }

    private async void DirectCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.DirectCapture);
    }

    private async void RegionCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.RegionCapture);
    }

    private async void FullscreenCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.FullscreenCapture);
    }

    private async void MonitorCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.MonitorCapture);
    }

    private async void AreaRecordingHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.AreaRecording);
    }

    private async void UnitRegionCaptureHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.UnitRegionCapture);
    }

    private async void UnitRegionRecordingHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.UnitRegionRecording);
    }

    private async void MonitorRecordingHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.MonitorRecording);
    }

    private async void CaptureHistoryHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.CaptureHistory);
    }

    private async void ShowMainWindowHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await EditHotkeyAsync(AppCommandKind.ShowMainWindow);
    }

    private void PrintScreenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _printScreenShortcut.OpenSettings();
            SettingsStatusText.Text = "Windows PrintScreen 설정을 열었습니다. 블루투스 및 장치 > 키보드에서 Print screen 키를 사용하여 화면 캡처 열기 옵션을 끈 뒤 단축키를 다시 저장하세요.";
        }
        catch (Exception ex)
        {
            SettingsStatusText.Text = $"Windows PrintScreen 설정을 열 수 없습니다. {ex.Message}";
        }
    }

    private async Task EditHotkeyAsync(AppCommandKind commandKind)
    {
        var dialog = new HotkeyEditorDialog(GetHotkey(commandKind))
        {
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary && !dialog.WasCleared)
        {
            return;
        }

        var updatedSettings = SetHotkey(_settings, commandKind, dialog.SelectedGesture);
        if (HasDuplicateHotkeys(updatedSettings))
        {
            SettingsStatusText.Text = "같은 단축키가 이미 설정되어 있습니다.";
            return;
        }

        await SaveSettingsAsync(updatedSettings);
    }

    // 저장에 성공한 설정만 반영하고 컨트롤 갱신으로 추가 저장이 발생하지 않도록 합니다.
    private async Task SaveSettingsAsync(AppSettings settings)
    {
        await AppServices.SaveSettingsAsync(settings);
        _settings = settings;
        LoadSettingsToControls();
        var registrationFailures = (AppServices.MainWindow as EzShot.App.MainWindow)?.RefreshGlobalHotkeys()
            ?? Array.Empty<HotkeyRegistrationFailure>();
        SetHotkeyRegistrationStatus(registrationFailures);
    }

    private void RefreshHotkeyButtons()
    {
        DirectCaptureHotkeyButton.Content = _settings.DirectCaptureHotkey.DisplayText;
        RegionCaptureHotkeyButton.Content = _settings.RegionCaptureHotkey.DisplayText;
        FullscreenCaptureHotkeyButton.Content = _settings.FullscreenCaptureHotkey.DisplayText;
        MonitorCaptureHotkeyButton.Content = _settings.MonitorCaptureHotkey.DisplayText;
        UnitRegionCaptureHotkeyButton.Content = _settings.UnitRegionCaptureHotkey.DisplayText;
        AreaRecordingHotkeyButton.Content = _settings.AreaRecordingHotkey.DisplayText;
        UnitRegionRecordingHotkeyButton.Content = _settings.UnitRegionRecordingHotkey.DisplayText;
        MonitorRecordingHotkeyButton.Content = _settings.MonitorRecordingHotkey.DisplayText;
        CaptureHistoryHotkeyButton.Content = _settings.CaptureHistoryHotkey.DisplayText;
        ShowMainWindowHotkeyButton.Content = _settings.ShowMainWindowHotkey.DisplayText;
    }

    // 상위 로딩 상태를 보존하면서 프레임률 선택만 갱신합니다.
    private void SelectFrameRate(int frameRate)
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            for (var index = 0; index < RecordingFrameRateComboBox.Items.Count; index++)
            {
                if (RecordingFrameRateComboBox.Items[index] is ComboBoxItem item
                    && int.TryParse(item.Content?.ToString(), out var itemFrameRate)
                    && itemFrameRate == frameRate)
                {
                    RecordingFrameRateComboBox.SelectedIndex = index;
                    return;
                }
            }

            RecordingFrameRateComboBox.SelectedIndex = 2;
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    // 상위 로딩 상태를 보존하면서 인코딩 프로필 선택만 갱신합니다.
    private void SelectRecordingQualityProfile(RecordingQualityProfile profile)
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            for (var index = 0; index < RecordingQualityProfileComboBox.Items.Count; index++)
            {
                if (RecordingQualityProfileComboBox.Items[index] is ComboBoxItem item
                    && item.Tag is string tag
                    && TryParseRecordingQualityProfile(tag, out var itemProfile)
                    && itemProfile == profile)
                {
                    RecordingQualityProfileComboBox.SelectedIndex = index;
                    return;
                }
            }

            RecordingQualityProfileComboBox.SelectedIndex = 0;
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    private static bool TryParseRecordingQualityProfile(string tag, out RecordingQualityProfile profile)
    {
        switch (tag)
        {
            case "Standard":
                profile = RecordingQualityProfile.Standard;
                return true;
            case "Game":
                profile = RecordingQualityProfile.Game;
                return true;
            case "StorageSaver":
                profile = RecordingQualityProfile.StorageSaver;
                return true;
            case "HighQuality":
                profile = RecordingQualityProfile.HighQuality;
                return true;
            default:
                profile = RecordingQualityProfile.Standard;
                return false;
        }
    }

    private HotkeyGesture GetHotkey(AppCommandKind commandKind)
    {
        return commandKind switch
        {
            AppCommandKind.DirectCapture => _settings.DirectCaptureHotkey,
            AppCommandKind.RegionCapture => _settings.RegionCaptureHotkey,
            AppCommandKind.FullscreenCapture => _settings.FullscreenCaptureHotkey,
            AppCommandKind.MonitorCapture => _settings.MonitorCaptureHotkey,
            AppCommandKind.UnitRegionCapture => _settings.UnitRegionCaptureHotkey,
            AppCommandKind.AreaRecording => _settings.AreaRecordingHotkey,
            AppCommandKind.UnitRegionRecording => _settings.UnitRegionRecordingHotkey,
            AppCommandKind.MonitorRecording => _settings.MonitorRecordingHotkey,
            AppCommandKind.CaptureHistory => _settings.CaptureHistoryHotkey,
            AppCommandKind.ShowMainWindow => _settings.ShowMainWindowHotkey,
            _ => HotkeyGesture.None
        };
    }

    private static AppSettings SetHotkey(
        AppSettings settings,
        AppCommandKind commandKind,
        HotkeyGesture gesture)
    {
        return commandKind switch
        {
            AppCommandKind.DirectCapture => settings with { DirectCaptureHotkey = gesture },
            AppCommandKind.RegionCapture => settings with { RegionCaptureHotkey = gesture },
            AppCommandKind.FullscreenCapture => settings with { FullscreenCaptureHotkey = gesture },
            AppCommandKind.MonitorCapture => settings with { MonitorCaptureHotkey = gesture },
            AppCommandKind.UnitRegionCapture => settings with { UnitRegionCaptureHotkey = gesture },
            AppCommandKind.AreaRecording => settings with { AreaRecordingHotkey = gesture },
            AppCommandKind.UnitRegionRecording => settings with { UnitRegionRecordingHotkey = gesture },
            AppCommandKind.MonitorRecording => settings with { MonitorRecordingHotkey = gesture },
            AppCommandKind.CaptureHistory => settings with { CaptureHistoryHotkey = gesture },
            AppCommandKind.ShowMainWindow => settings with { ShowMainWindowHotkey = gesture },
            _ => settings
        };
    }

    private static bool HasDuplicateHotkeys(AppSettings settings)
    {
        var assignedHotkeys = new[]
            {
                settings.DirectCaptureHotkey,
                settings.RegionCaptureHotkey,
                settings.FullscreenCaptureHotkey,
                settings.MonitorCaptureHotkey,
                settings.UnitRegionCaptureHotkey,
                settings.AreaRecordingHotkey,
                settings.UnitRegionRecordingHotkey,
                settings.MonitorRecordingHotkey,
                settings.CaptureHistoryHotkey,
                settings.ShowMainWindowHotkey
            }
            .Where(gesture => gesture.IsAssigned)
            .Select(gesture => gesture.DisplayText)
            .ToArray();

        return assignedHotkeys.Length != assignedHotkeys.Distinct(StringComparer.Ordinal).Count();
    }

    private void SetHotkeyRegistrationStatus(IReadOnlyList<HotkeyRegistrationFailure> registrationFailures)
    {
        if (registrationFailures.Count == 0)
        {
            SettingsStatusText.Text = "설정이 저장되었습니다.";
            return;
        }

        var failedHotkeys = string.Join(", ", registrationFailures.Select(failure => failure.Gesture.DisplayText));
        var hasPrintScreenFailure = registrationFailures.Any(
            failure => failure.Gesture.Key == HotkeyGesture.PrintScreenKey);

        SettingsStatusText.Text = hasPrintScreenFailure
            ? $"설정은 저장됐지만 단축키 등록에 실패했습니다: {failedHotkeys}. Windows 화면 캡처나 다른 앱이 사용 중일 수 있습니다. PrintScreen은 Windows PrintScreen 설정을 열어 블루투스 및 장치 > 키보드에서 Print screen 키를 사용하여 화면 캡처 열기 옵션을 끈 뒤 다시 저장하세요."
            : $"설정은 저장됐지만 단축키 등록에 실패했습니다: {failedHotkeys}. Windows나 다른 앱이 이미 사용 중인 조합일 수 있습니다.";
    }
}
