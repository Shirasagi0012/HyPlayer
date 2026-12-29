using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.History.Services;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.UI.Dialogs;
using Kawazu;

namespace HyPlayer.Features.Settings;

public sealed partial class Settings : UserControl
{
    private readonly IHistoryService _history = Ioc.Default.GetRequiredService<IHistoryService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IPlaybackControlService _playbackControl = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly IPlaybackMemoryService _playbackMemory = Ioc.Default.GetRequiredService<IPlaybackMemoryService>();
    private readonly IProviderNetworkConfigurationProvidable _providerNetworkConfiguration =
        Ioc.Default.GetRequiredService<IProviderNetworkConfigurationProvidable>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly IKeyboardShortcutService _keyboardShortcuts = Ioc.Default.GetRequiredService<IKeyboardShortcutService>();
    private readonly SidebarLayout _sidebarLayout = Ioc.Default.GetRequiredService<SidebarLayout>();
    private readonly AppearanceCustomizer _appearance = Ioc.Default.GetRequiredService<AppearanceCustomizer>();
    private readonly HttpClient _httpClient = Ioc.Default.GetRequiredService<HttpClient>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly ILyricRenderSettingsService _lyricRenderSettings = Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();

    private readonly IPlayer _player = Ioc.Default.GetRequiredService<IPlayer>();
    private readonly IExclusiveAudioPlayer? _exclusivePlayer;
    private readonly IAudioDeviceProvider _audioDeviceProvider =
        Ioc.Default.GetService<IAudioDeviceProvider>() ?? new UnsupportedAudioDeviceProvider();
    private readonly IDolbyDecodeTester _dolbyTester =
        Ioc.Default.GetService<IDolbyDecodeTester>() ?? new UnsupportedDolbyDecodeTester();
    private readonly IDesktopLyricService _desktopLyrics =
        Ioc.Default.GetService<IDesktopLyricService>() ?? new UnsupportedDesktopLyricService();
    private readonly IPowerMonitorService _powerMonitor =
        Ioc.Default.GetService<IPowerMonitorService>() ?? new UnsupportedPowerMonitorService();
    private readonly IStoreUpdateProvider _storeUpdateProvider =
        Ioc.Default.GetService<IStoreUpdateProvider>() ?? new UnsupportedStoreUpdateProvider();

    private int _elapse = 10;
    private bool _isUpdatingControls;
    private CancellationTokenSource? _dolbyTest;

    public PlaybackSettings Playback { get; } = Ioc.Default.GetRequiredService<PlaybackSettings>();
    public IDynamicCoverService DynamicCover { get; } = Ioc.Default.GetRequiredService<IDynamicCoverService>();
    public UISettings UI { get; } = Ioc.Default.GetRequiredService<UISettings>();
    public ApiSettings Api { get; } = Ioc.Default.GetRequiredService<ApiSettings>();
    public LyricSettings Lyric { get; } = Ioc.Default.GetRequiredService<LyricSettings>();
    public DownloadSettings Download { get; } = Ioc.Default.GetRequiredService<DownloadSettings>();
    public LocalLibrarySettings LocalLibrary { get; } = Ioc.Default.GetRequiredService<LocalLibrarySettings>();

    public bool SupportsExclusiveAudio => _exclusivePlayer is not null;
    public bool SupportsAudioDeviceSelection => _audioDeviceProvider.IsSupported;
    public bool SupportsDolbyPlayback => _player.SupportsDolbyNativePlayback;
    public bool SupportsDolbyTest => _dolbyTester.IsSupported;
    public bool SupportsDesktopLyrics => _desktopLyrics.IsSupported;
    public bool SupportsPowerMonitor => _powerMonitor.IsSupported;
    public bool SupportsStoreUpdate => _storeUpdateProvider.IsSupported;

    public double IsolationScaleValue
    {
        get => Math.Clamp(Lyric.IsolationScale, 0.1f, 1.5f);
        set => Lyric.IsolationScale = (float)Math.Clamp(Math.Round(value, 2), 0.1, 1.5);
    }

    public double CustomTintOpacityValue
    {
        get => Math.Clamp(UI.CustomTintOpacity, 0d, 1d);
        set => UI.CustomTintOpacity = Math.Clamp(value, 0d, 1d);
    }

    public double CustomTintLuminosityOpacityValue
    {
        get => Math.Clamp(UI.CustomTintLuminosityOpacity, 0d, 1d);
        set => UI.CustomTintLuminosityOpacity = Math.Clamp(value, 0d, 1d);
    }

    public ObservableCollection<KeyboardShortcutEntry> Shortcuts => _keyboardShortcuts.Entries;
    public ObservableCollection<SidebarSection> SidebarSections => _sidebarLayout.Sections;

    public static readonly Lazy<List<FontInfo>> SystemFonts =
        new(GetAllFonts, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<List<FontInfo>> UiFonts =
        new(() => [new FontInfo { Name = "默认", Value = string.Empty }, .. SystemFonts.Value]);

    public Settings()
    {
        _exclusivePlayer = Ioc.Default.GetService<IExclusiveAudioPlayer>() ?? _player as IExclusiveAudioPlayer;
        _isUpdatingControls = true;
        InitializeComponent();
        DataContext = this;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _isUpdatingControls = true;
        if (_exclusivePlayer is not null)
        {
            _exclusivePlayer.OutputChanged -= OnOutputChanged;
            _exclusivePlayer.OutputChanged += OnOutputChanged;
            RefreshOutputStatus();
        }

        var kawazu = Ioc.Default.GetRequiredService<IKawazuStateService>();
        RomajiStatus.Content = kawazu.Converter is null ? "请下载 Kawazu 资源文件" : "可以转换";
        ButtonDownloadRomaji.IsVisible = kawazu.Converter is null;

        if (Playback.AudioRate.EndsWith('0') || Download.DownloadAudioRate.EndsWith('0'))
        {
            Playback.AudioRate = "exhigh";
            Download.DownloadAudioRate = "hires";
        }

        SelectComboItemByTag(ComboBoxSongBr, Playback.AudioRate);
        SelectComboItemByTag(ComboBoxSongDownloadBr, Download.DownloadAudioRate);
        SelectComboItemByTag(TransitionMode, Playback.TransitionId);

        UntimedSweepToggle.IsChecked = IsUntimedSweepDisabled();
        RefreshLyricColorInputs();
        ApplyNewAcrylicPreview();

        if (Playback.DynamicCoverEnabled)
            CheckAppleMusicDynamicCover();

        TextBoxXREALIP.Text = Api.RealIp ?? string.Empty;

        _elapse = 10;
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionCode.Text = $"Version {version?.Major ?? 2}.{version?.Minor ?? 0}.{version?.Build ?? 0} (.NET 10 / Avalonia 12)";
#if DEBUG
        VersionCode.Text += " Debug";
#endif
        DeviceInfo.Text = AppData.Current.InstallationId.ToString();
        _isUpdatingControls = false;

        _ = RefreshCacheUsageAsync();
        _taskRunner.Forget(LoadFontsAsync(), "enumerate system fonts");
        if (SupportsAudioDeviceSelection)
            _taskRunner.Forget(LoadAudioDevicesAsync(), "enumerate audio render devices");
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        _dolbyTest?.Cancel();
        if (_exclusivePlayer is not null)
            _exclusivePlayer.OutputChanged -= OnOutputChanged;
        _keyboardShortcuts.CancelCapture();
    }

    private static void SelectComboItemByTag(ComboBox comboBox, string? tag)
    {
        for (var i = 0; i < comboBox.Items.Count; i++)
        {
            if (comboBox.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedIndex = i;
                return;
            }
        }
    }

    // ── Audio Output Status & Device Selection (Windows / Chopin) ──

    private void OnOutputChanged()
    {
        Dispatcher.UIThread.Post(RefreshOutputStatus);
    }

    private void RefreshOutputStatus()
    {
        if (_exclusivePlayer is null) return;

        if (!_player.IsInitialized)
            AudioOutputStatus.Text = "尚未初始化";
        else if (_exclusivePlayer.IsNativePlayback)
            AudioOutputStatus.Text = "系统 MediaPlayer · 杜比全景声";
        else if (_exclusivePlayer.IsExclusiveActive)
        {
            var format = _exclusivePlayer.ExclusiveFloat ? "浮点" : "PCM";
            var detail = OutputDetail();
            AudioOutputStatus.Text =
                $"WASAPI 独占 · {_exclusivePlayer.SampleRate} Hz · {_exclusivePlayer.ExclusiveBitDepth} 位 {format} · 双声道{detail}";
        }
        else if (_exclusivePlayer.ExclusiveFailure is { } error)
        {
            var reason = error switch
            {
                unchecked((int)0x8889000E) => "设备未允许独占",
                unchecked((int)0x8889000A) => "设备被占用",
                unchecked((int)0x88890008) => "设备不支持当前格式",
                _ => $"独占失败 0x{error:X8}"
            };
            var source = _exclusivePlayer.SourceSampleRate;
            AudioOutputStatus.Text = source == 0
                ? $"共享模式（{reason}）"
                : $"共享模式（{reason}） · 音源 {source} Hz";
        }
        else if (_exclusivePlayer.ExclusiveRequested)
            AudioOutputStatus.Text = _player.GlobalPlaybackStatus == PlaybackStatus.Playing
                ? "正在申请独占…"
                : "等待播放，未占用设备";
        else
            AudioOutputStatus.Text = "共享模式";

        string OutputDetail()
        {
            var muted = _player.IsMuted || _player.Volume == 0 ? " · 已静音" : "";
            if (_exclusivePlayer.IsBitPerfectActive) return " · Bit-perfect";
            if (!Playback.MatchSourceRate) return muted;
            var rate = _exclusivePlayer.SourceSampleRate;
            if (rate == 0) return $" · 未识别源采样率{muted}";
            if (rate != _exclusivePlayer.SampleRate) return $" · 音源 {rate} Hz，已重采样{muted}";
            if (muted.Length != 0) return $" · 已跟随音源{muted}";
            return _exclusivePlayer.BitPerfectRequested ? " · 当前格式不支持原样输出" : " · 已跟随音源";
        }
    }

    private async Task LoadAudioDevicesAsync()
    {
        if (!SupportsAudioDeviceSelection) return;
        try
        {
            var devices = await _audioDeviceProvider.GetRenderDevicesAsync();
            var options = new List<AudioDeviceOption>(devices.Count + 1)
            {
                new() { Id = string.Empty, Name = "系统默认设备" }
            };
            foreach (var device in devices)
            {
                var label = device.IsDefault ? $"{device.Name}（默认）" : device.Name;
                options.Add(new AudioDeviceOption { Id = device.Id, Name = label });
            }

            var currentId = Playback.AudioRenderDevice ?? string.Empty;
            if (!string.IsNullOrEmpty(currentId) &&
                !options.Any(o => string.Equals(o.Id, currentId, StringComparison.OrdinalIgnoreCase)))
            {
                var fallbackName = await _audioDeviceProvider.GetDeviceDisplayNameAsync(currentId) ?? currentId;
                options.Add(new AudioDeviceOption { Id = currentId, Name = $"{fallbackName}（已保存）" });
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _isUpdatingControls = true;
                AudioDeviceComboBox.ItemsSource = options;
                AudioDeviceComboBox.SelectedItem = options.FirstOrDefault(o =>
                    string.Equals(o.Id, currentId, StringComparison.OrdinalIgnoreCase)) ?? options[0];
                _isUpdatingControls = false;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Enumerate audio devices failed: {ex.Message}");
        }
    }

    private void AudioDeviceComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (AudioDeviceComboBox.SelectedItem is AudioDeviceOption option &&
            !string.Equals(Playback.AudioRenderDevice, option.Id, StringComparison.OrdinalIgnoreCase))
        {
            Playback.AudioRenderDevice = option.Id;
        }
    }

    private void BtnRefreshAudioDevices_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(LoadAudioDevicesAsync(), "refresh audio render devices");
    }

    private void BtnChangeToDefaultAudioRenderDevice_Click(object? sender, RoutedEventArgs e)
    {
        Playback.AudioRenderDevice = string.Empty;
        if (AudioDeviceComboBox.ItemsSource is List<AudioDeviceOption> { Count: > 0 } options)
        {
            _isUpdatingControls = true;
            AudioDeviceComboBox.SelectedItem = options[0];
            _isUpdatingControls = false;
        }
    }

    private async void TestDolbyButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_dolbyTest is not null || !SupportsDolbyTest) return;
        if (!_auth.IsLoggedIn)
        {
            DolbyAtmosCard.Description = "账号未登录";
            return;
        }

        if (_exclusivePlayer is { IsExclusiveActive: true })
        {
            _notification.ShowMessage("请先暂停播放", "独占输出正在使用音频设备，暂时无法测试解码。");
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _dolbyTest = timeout;
        TestDolbyButton.IsEnabled = false;
        TestDolbyButton.Content = "测试中…";
        try
        {
            var message = await _dolbyTester.TestDecodeAsync(Playback.AudioRenderDevice, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            DolbyAtmosCard.Description = message;
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) DolbyAtmosCard.Description = "测试超时，请检查网络和音频设备后重试。";
        }
        catch (Exception ex)
        {
            DolbyAtmosCard.Description = $"无法完成解码测试，请检查系统解码器和音频设备（0x{ex.HResult:X8}）。";
        }
        finally
        {
            _dolbyTest = null;
            TestDolbyButton.IsEnabled = true;
            TestDolbyButton.Content = "测试解码";
        }
    }

    // ── Dynamic Cover & Untimed Sweep & Lyric Colors ──

    private void DynamicCoverToggle_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (sender is ToggleSwitch { IsChecked: true })
            CheckAppleMusicDynamicCover();
    }

    private void CheckAppleMusicDynamicCover()
    {
        _taskRunner.Forget(DynamicCover.CheckAppleMusicAsync(), "check apple music dynamic cover");
    }

    private bool IsUntimedSweepDisabled()
    {
        var focused = _lyricRenderSettings.Current.Focused;
        return focused.UntimedHighlight != UntimedHighlightMode.InferWords &&
               focused.UntimedLift != UntimedLiftMode.InferWords;
    }

    private void UntimedSweepToggle_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        var disabled = UntimedSweepToggle.IsChecked == true;
        if (_isUpdatingControls || disabled == IsUntimedSweepDisabled()) return;
        var current = _lyricRenderSettings.Current;
        _lyricRenderSettings.Commit(current with
        {
            Focused = current.Focused with
            {
                UntimedHighlight = disabled ? UntimedHighlightMode.WholeLine : UntimedHighlightMode.InferWords,
                UntimedLift = disabled ? UntimedLiftMode.DoNotLift : UntimedLiftMode.InferWords
            }
        });
    }

    private void RefreshLyricColorInputs()
    {
        UpdateColorInput(PureLyricIdleSwatch, PureLyricIdleHexBox, Lyric.PureLyricIdleColor);
        UpdateColorInput(PureLyricFocusingSwatch, PureLyricFocusingHexBox, Lyric.PureLyricFocusingColor);
        UpdateColorInput(KaraokeLyricFocusingSwatch, KaraokeLyricFocusingHexBox, Lyric.KaraokeLyricFocusingColor);
    }

    private static void UpdateColorInput(Border swatch, TextBox hexBox, Color? color)
    {
        swatch.Background = color is { } c ? new SolidColorBrush(c) : Brushes.Transparent;
        hexBox.Text = color is { } v ? $"#{v.A:X2}{v.R:X2}{v.G:X2}{v.B:X2}" : string.Empty;
    }

    private bool TryParseColorInput(string? text, out Color color)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith('#'))
            trimmed = "#" + trimmed;
        if (Color.TryParse(trimmed, out color))
            return true;
        _notification.ShowMessage("颜色格式无效", "请输入 #RRGGBB 或 #AARRGGBB 格式的十六进制颜色。");
        return false;
    }

    private void ConfirmPureLyricIdleColor(object? sender, RoutedEventArgs e)
    {
        if (!TryParseColorInput(PureLyricIdleHexBox.Text, out var color)) return;
        Lyric.PureLyricIdleColor = color;
        UpdateColorInput(PureLyricIdleSwatch, PureLyricIdleHexBox, color);
    }

    private void ResetPureLyricIdleColor(object? sender, RoutedEventArgs e)
    {
        Lyric.PureLyricIdleColor = null;
        UpdateColorInput(PureLyricIdleSwatch, PureLyricIdleHexBox, null);
    }

    private void ConfirmPureLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        if (!TryParseColorInput(PureLyricFocusingHexBox.Text, out var color)) return;
        Lyric.PureLyricFocusingColor = color;
        UpdateColorInput(PureLyricFocusingSwatch, PureLyricFocusingHexBox, color);
    }

    private void ResetPureLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        Lyric.PureLyricFocusingColor = null;
        UpdateColorInput(PureLyricFocusingSwatch, PureLyricFocusingHexBox, null);
    }

    private void ConfirmKaraokLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        if (!TryParseColorInput(KaraokeLyricFocusingHexBox.Text, out var color)) return;
        Lyric.KaraokeLyricFocusingColor = color;
        UpdateColorInput(KaraokeLyricFocusingSwatch, KaraokeLyricFocusingHexBox, color);
    }

    private void ResetKaraokLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        Lyric.KaraokeLyricFocusingColor = null;
        UpdateColorInput(KaraokeLyricFocusingSwatch, KaraokeLyricFocusingHexBox, null);
    }

    private void AcrylicSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyNewAcrylicPreview();
    }

    private void ApplyNewAcrylicPreview()
    {
        if (PreviewAcrylic is null || TintOpacitySlider is null || TintOpacityLuminositySlider is null) return;
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        PreviewAcrylic.TintColor = isLight ? Colors.White : Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C);
        PreviewAcrylic.FallbackColor = PreviewAcrylic.TintColor;
        PreviewAcrylic.TintOpacity = Math.Clamp(TintOpacitySlider.Value, 0d, 1d);
        PreviewAcrylic.TintLuminosityOpacity = Math.Clamp(TintOpacityLuminositySlider.Value, 0d, 1d);
    }

    // ── Fonts & Cache & Appearance ──

    private async Task LoadFontsAsync()
    {
        var fonts = await Task.Run(() => SystemFonts.Value);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _isUpdatingControls = true;
            FontBox.ItemsSource = fonts;
            FontBox.SelectedItem = fonts.FirstOrDefault(f =>
                string.Equals(f.Value, Lyric.LyricFontFamily, StringComparison.OrdinalIgnoreCase));
            var uiFonts = UiFonts.Value;
            UiFontBox.ItemsSource = uiFonts;
            UiFontBox.SelectedItem = uiFonts.FirstOrDefault(f =>
                string.Equals(f.Value, UI.CustomUiFontFamily, StringComparison.OrdinalIgnoreCase)) ?? uiFonts.FirstOrDefault();
            _isUpdatingControls = false;
        });
    }

    private void FontBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (FontBox.SelectedItem is FontInfo info)
            Lyric.LyricFontFamily = info.Value;
    }

    private void UiFontBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (UiFontBox.SelectedItem is FontInfo info)
            UI.CustomUiFontFamily = info.Value;
    }

    private static List<FontInfo> GetAllFonts()
    {
        try
        {
            return FontManager.Current.SystemFonts
                .Select(f => f.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => new FontInfo { Name = n, Value = n })
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private async Task RefreshCacheUsageAsync()
    {
        try
        {
            var used = await StorageMaintenance.GetCacheUsageAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
                CacheLimitCard.Description = $"当前已使用 {StorageMaintenance.FormatSize(used)} · 超出上限时自动清理最早缓存");
        }
        catch
        {
        }
    }

    private void ShortcutCapture_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: KeyboardShortcutEntry entry })
            _keyboardShortcuts.BeginCapture(entry);
    }

    private void ShortcutClear_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: KeyboardShortcutEntry entry })
            _keyboardShortcuts.Clear(entry);
    }

    private void ShortcutResetAll_Click(object? sender, RoutedEventArgs e)
    {
        _keyboardShortcuts.ResetAll();
    }

    private void SidebarReset_Click(object? sender, RoutedEventArgs e)
    {
        _sidebarLayout.ResetToDefault();
    }

    private async void PickBackgroundImage_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _appearance.PickBackgroundAsync();
        }
        catch (Exception ex)
        {
            _notification.ShowException("设置背景图失败", ex);
        }
    }

    private async void RemoveBackgroundImage_Click(object? sender, RoutedEventArgs e)
    {
        await _appearance.RemoveBackgroundAsync();
    }

    private void ThemeComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || Avalonia.Application.Current is not { } app) return;
        app.RequestedThemeVariant = UI.ThemeRequest switch
        {
            ThemeRequest.Light => ThemeVariant.Light,
            ThemeRequest.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
        ApplyNewAcrylicPreview();
    }

    private void TransitionMode_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (TransitionMode.SelectedItem is not ComboBoxItem { Tag: string transitionId }
            || transitionId is not ("dir" or "gap" or "xfd" or "fde" or "mix")
            || transitionId == Playback.TransitionId)
            return;

        Playback.TransitionId = transitionId;
        _taskRunner.Forget(_playbackControl.SetTransitionAsync(transitionId), "change track transition");
    }

    private void ComboBoxSongBr_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (ComboBoxSongBr.SelectedItem is ComboBoxItem { Tag: string rate })
            Playback.AudioRate = rate;
    }

    private void ComboBoxSongDownloadBr_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        if (ComboBoxSongDownloadBr.SelectedItem is ComboBoxItem { Tag: string rate })
            Download.DownloadAudioRate = rate;
    }

    private void ButtonXREALIPSave_OnClick(object? sender, RoutedEventArgs e)
    {
        var xRealIp = string.IsNullOrWhiteSpace(TextBoxXREALIP.Text) ? null : TextBoxXREALIP.Text.Trim();
        Api.RealIp = xRealIp;
        _providerNetworkConfiguration.ConfigureClientNetwork(xRealIp, Api.UseHttp);
        _notification.ShowMessage("已保存 X-Real-IP");
    }

    private async void DownloadRomaji_Click(object? sender, RoutedEventArgs e)
    {
        ButtonDownloadRomaji.IsEnabled = false;
        RomajiStatus.Content = "正在下载 Kawazu 资源文件，请稍候…";
        var zipPath = AppData.Current.GetPath(AppDataArea.Cache, "RomajiData.zip");
        try
        {
            using var response = await _httpClient.GetAsync("https://api.kengwang.com.cn/hyplayer/getromaji.php");
            response.EnsureSuccessStatusCode();
            await using (var fs = File.Create(zipPath))
                await response.Content.CopyToAsync(fs);

            RomajiStatus.Content = "正在解压…";
            var extractPath = AppData.Current.GetPath(AppDataArea.Local, "Romaji");
            Directory.CreateDirectory(extractPath);
            ZipFile.ExtractToDirectory(zipPath, extractPath, overwriteFiles: true);
            File.Delete(zipPath);

            Ioc.Default.GetRequiredService<IKawazuStateService>().Converter = new KawazuConverter(extractPath);
            RomajiStatus.Content = "可以转换";
            ButtonDownloadRomaji.IsVisible = false;
        }
        catch (Exception ex)
        {
            RomajiStatus.Content = "下载或解压失败: " + ex.Message;
            ButtonDownloadRomaji.IsEnabled = true;
        }
    }

    private async void AboutRomaji_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new FAContentDialog
        {
            Title = "关于罗马字设置",
            Content = "HyPlayer 支持使用：\n• 网易云音乐：网易云提供的罗马字歌词\n• Kawazu：内置日语罗马字转换器（需下载资源包）\n• 自动选择：优先使用网易云提供的罗马字；如没有则使用 Kawazu",
            CloseButtonText = "好的"
        };
        await ShowSettingsDialogAsync(dialog);
    }

    private async void OpenThirdPartyLyricSources_Click(object? sender, RoutedEventArgs e)
    {
        await ShowSettingsDialogAsync(new ThirdPartyLyricSourcesDialog());
    }

    private async Task ShowSettingsDialogAsync(FAContentDialog dialog)
    {
        if (TopLevel.GetTopLevel(this) is { } owner)
            await dialog.ShowAsync(owner);
    }

    private async void OpenLyricEffectSettings_Click(object? sender, RoutedEventArgs e)
    {
        await ShowSettingsDialogAsync(new LyricEffectSettingsDialog());
    }

    private async void OpenFocusedLyricEffectSettings_Click(object? sender, RoutedEventArgs e)
    {
        await ShowSettingsDialogAsync(new FocusedLyricEffectSettingsDialog());
        _isUpdatingControls = true;
        UntimedSweepToggle.IsChecked = IsUntimedSweepDisabled();
        _isUpdatingControls = false;
    }

    private async void OpenAutoMixSettings_Click(object? sender, RoutedEventArgs e)
    {
        await ShowSettingsDialogAsync(new AutoMixSettingsDialog());
    }

    private async void ButtonDownloadSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        var folder = await AvaloniaPlatformBridge.PickFolderAsync("选择下载目录");
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (await FolderAccessGuard.EnsureWritableAsync(folder, "下载的歌曲")
            && await StorageMigrationPrompt.OfferAsync("下载的歌曲", await Download.GetDownloadDirectoryAsync(), folder,
                StorageContentKind.Music))
        {
            Download.DownloadDirectory = folder;
            LocalLibrary.NotifyDownloadDirectoryChanged();
        }
    }

    private async void ButtonDownloadReset_OnClick(object? sender, RoutedEventArgs e)
    {
        var target = await Download.GetDefaultDownloadDirectoryAsync();
        if (!await StorageMigrationPrompt.OfferAsync("下载的歌曲", await Download.GetDownloadDirectoryAsync(), target,
                StorageContentKind.Music))
            return;

        Download.ResetDownloadDirectory();
        LocalLibrary.NotifyDownloadDirectoryChanged();
    }

    private async void ButtonSearchingSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        var folder = await AvaloniaPlatformBridge.PickFolderAsync("选择本地音乐目录");
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (await FolderAccessGuard.EnsureWritableAsync(folder, "本地音乐索引")
            && await StorageMigrationPrompt.OfferAsync("本地音乐", LocalLibrary.SearchDirectory, folder,
                StorageContentKind.Music))
        {
            LocalLibrary.SearchDirectory = folder;
        }
    }

    private async void ButtonSearchingReset_OnClick(object? sender, RoutedEventArgs e)
    {
        var target = await Download.GetDownloadDirectoryAsync();
        if (!await StorageMigrationPrompt.OfferAsync("本地音乐", LocalLibrary.SearchDirectory, target,
                StorageContentKind.Music))
            return;

        LocalLibrary.ResetSearchDirectory();
    }

    private async void ButtonCacheSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        var folder = await AvaloniaPlatformBridge.PickFolderAsync("选择缓存目录");
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (await FolderAccessGuard.EnsureWritableAsync(folder, "缓存")
            && await StorageMigrationPrompt.OfferAsync("缓存", Playback.CacheDirectory, folder,
                StorageContentKind.Cache))
        {
            Playback.CacheDirectory = folder;
            _ = RefreshCacheUsageAsync();
        }
    }

    private async void ButtonCacheReset_OnClick(object? sender, RoutedEventArgs e)
    {
        var defaultCache = AppData.Current.GetRootPath(AppDataArea.Cache);
        if (!await StorageMigrationPrompt.OfferAsync("缓存", Playback.CacheDirectory, defaultCache,
                StorageContentKind.Cache))
            return;

        Playback.ResetCacheDirectory();
        _ = RefreshCacheUsageAsync();
    }

    private async void BtnClearCache_Click(object? sender, RoutedEventArgs e)
    {
        await SimpleCacher.ClearAllCacheAsync();
        await StorageMaintenance.ClearAudioCacheAsync();
        _notification.ShowMessage("已清空缓存");
        _ = RefreshCacheUsageAsync();
    }

    private async void ClearHistory_Click(object? sender, RoutedEventArgs e)
    {
        await _history.ClearHistoryAsync();
        await _playbackMemory.ClearAsync();
        _notification.ShowMessage("已清除播放历史");
    }

    private void DisplayMaintain_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (UI.DisplayMaintain)
            Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestActive();
        else
            Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestRelease();
    }

    private async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        await UpdateManager.PopupVersionCheck();
    }

    private void CheckCanaryChannelButton_Click(object? sender, RoutedEventArgs e)
    {
        _ = UpdateManager.GetUserCanaryChannelAvailability(CanaryEmail.Text ?? string.Empty);
    }

    private async void CopyDeviceCode_Click(object? sender, RoutedEventArgs e)
    {
        await AvaloniaPlatformBridge.TryCopyTextAsync(AppData.Current.InstallationId.ToString());
        _notification.ShowMessage("已复制设备识别码");
    }

    private void UIElement_OnTapped(object? sender, TappedEventArgs e)
    {
        if (_elapse-- <= 0)
        {
            _elapse = 10;
            _navigation.Navigate(typeof(TestPage));
        }
    }

    private void StackPanel_DoubleTapped(object? sender, TappedEventArgs e)
    {
        _elapse -= 2;
        if (_elapse <= 0)
            AppData.Current.LocalSettings.Set("CanDownload", true);
    }

    public sealed class FontInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }

    public sealed class AudioDeviceOption
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }
}
