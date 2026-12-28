using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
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
using HyPlayer.Features.History.Services;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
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

    private int _elapse = 10;
    private bool _isUpdatingControls;

    public PlaybackSettings Playback { get; } = Ioc.Default.GetRequiredService<PlaybackSettings>();
    public UISettings UI { get; } = Ioc.Default.GetRequiredService<UISettings>();
    public ApiSettings Api { get; } = Ioc.Default.GetRequiredService<ApiSettings>();
    public LyricSettings Lyric { get; } = Ioc.Default.GetRequiredService<LyricSettings>();
    public DownloadSettings Download { get; } = Ioc.Default.GetRequiredService<DownloadSettings>();
    public LocalLibrarySettings LocalLibrary { get; } = Ioc.Default.GetRequiredService<LocalLibrarySettings>();

    public ObservableCollection<KeyboardShortcutEntry> Shortcuts => _keyboardShortcuts.Entries;
    public ObservableCollection<SidebarSection> SidebarSections => _sidebarLayout.Sections;

    public static readonly Lazy<List<FontInfo>> SystemFonts =
        new(GetAllFonts, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<List<FontInfo>> UiFonts =
        new(() => [new FontInfo { Name = "默认", Value = string.Empty }, .. SystemFonts.Value]);

    public Settings()
    {
        _isUpdatingControls = true;
        InitializeComponent();
        DataContext = this;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _isUpdatingControls = true;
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
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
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
                CacheLimitCard.Description = $"当前已使用 {StorageMaintenance.FormatSize(used)}");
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
        // Android creates a view per Activity, so the lifetime may have no MainView.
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
}
