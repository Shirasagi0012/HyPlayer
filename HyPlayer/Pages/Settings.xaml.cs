#region

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;
using Kawazu;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class Settings : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly HttpClient _httpClient = Ioc.Default.GetRequiredService<HttpClient>();
    private readonly IDisplayKeepAwakeService _displayKeepAwake =
        Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>();

    private bool isbyprogram;
    private int _elapse = 10;


    public static readonly StyledProperty<bool> IsAdvancedLyricColorSettingsShowProperty =
        AvaloniaProperty.Register<Settings, bool>(nameof(IsAdvancedLyricColorSettingsShow));

    public Setting Setting => _setting;

    public bool IsDisplayKeepAwakeSupported => _displayKeepAwake.IsSupported;

    public bool IsStoreUpdateSupported =>
        Ioc.Default.GetRequiredService<IStoreUpdateService>().IsSupported;

    public bool IsWindowsSystemIntegrationSupported => OperatingSystem.IsWindows();

    public string SystemProxyDescription => OperatingSystem.IsWindows()
        ? "HyPlayer支持使用系统代理作为请求的代理服务器。\n请在设置代理后使用 cmd 运行下方解除网络环回（Loopback）指令，同时建议开启降级 HTTP。\n更改此选项之后需要重启 HyPlayer。"
        : "HyPlayer支持使用当前桌面环境提供的系统代理。\n更改此选项之后需要重启 HyPlayer。";

    public string DisplayKeepAwakeDescription => _displayKeepAwake.IsSupported
        ? string.Empty
        : "当前平台暂不支持保持屏幕常亮";

    public bool IsAdvancedLyricColorSettingsShow
    {
        get => (bool)GetValue(IsAdvancedLyricColorSettingsShowProperty);
        set => SetValue(IsAdvancedLyricColorSettingsShowProperty, value);
    }

    public Settings()
    {
        isbyprogram = true;
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {

        RomajiStatus.Content = Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv == null
            ? "请下载Kawazu资源文件"
            : "可以转换";
        ButtonDownloadRomaji.IsVisible = Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv == null;
        if (_setting.audioRate.EndsWith('0') || _setting.downloadAudioRate.EndsWith('0'))
        {
            _setting.audioRate = "exhigh";
            _setting.downloadAudioRate = "hires";
        }
        else
        {
            ComboBoxSongBr.SelectedIndex = ComboBoxSongBr.Items.IndexOf(ComboBoxSongBr.Items.First(t =>
                (t as ComboBoxItem)?.Tag?.ToString() == _setting.audioRate));
            ComboBoxSongDownloadBr.SelectedIndex = ComboBoxSongDownloadBr.Items.IndexOf(
                ComboBoxSongDownloadBr.Items.First(t =>
                    (t as ComboBoxItem)?.Tag?.ToString() == _setting.downloadAudioRate));
        }

        TextBoxXREALIP.Text = AppData.Current.LocalSettings.Get("xRealIp", "");
        var version = typeof(Settings).Assembly.GetName().Version ?? new Version();
        VersionCode.Text =
            $"Version {version.Major}.{version.Minor}.{version.Build}.{version.Revision}  (#{BuildInfo.CommitSha[..7]}@{BuildInfo.BuildBranchId})";
        DeviceInfo.Text = AppData.Current.InstallationId.ToString();
#if DEBUG
        VersionCode.Text += " Debug";
#endif
        FontBox.ItemsSource = GetAllFonts();
        isbyprogram = false;
    }

    private static List<FontInfo> GetAllFonts()
    {
        return [.. FontManager.Current.SystemFonts
            .Select(font => font.Name)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name)
            .Select(name => new FontInfo { Name = name, Value = name })];
    }
    public sealed class FontInfo
    {
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }

    private void FontBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (isbyprogram || FontBox.SelectedValue is not string fontFamily ||
            string.IsNullOrWhiteSpace(fontFamily))
        {
            return;
        }

        _setting.lyricFontFamily = fontFamily;
    }

    private async Task GetRomaji()
    {
        RomajiStatus.Content = "正在下载资源文件 请稍等";
        var archivePath = AppData.Current.GetPath(AppDataArea.Cache, "RomajiData.zip");
        try
        {
            if (File.Exists(archivePath))
                File.Delete(archivePath);
        }
        catch
        {
            // ignored
        }

        await HandleDownloadAsync(archivePath);
    }

    private async Task HandleDownloadAsync(string archivePath)
    {
        try
        {
            using var response = await _httpClient.GetAsync(
                "https://api.kengwang.com.cn/hyplayer/getromaji.php",
                HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var destination = new FileStream(
                archivePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true);

            var buffer = new byte[81920];
            long receivedBytes = 0;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead));
                receivedBytes += bytesRead;
                if (totalBytes is > 0)
                    RomajiStatus.Content = $"正在下载资源文件 ({receivedBytes * 100 / totalBytes.Value:D}%)";
            }

            if (receivedBytes <= 5000)
                throw new InvalidDataException("下载的罗马字资源文件无效。");

            await OnRomajiDownloadDone(archivePath);
        }
        catch (Exception e)
        {
            RomajiStatus.Content = "下载错误 " + e.Message;
        }
    }

    private async Task OnRomajiDownloadDone(string archivePath)
    {
        try
        {
            //下载完成
            //unzip
            RomajiStatus.Content = "正在解压,请稍等......";
            var path = AppData.Current.GetPath(AppDataArea.Local, "Romaji");
            Directory.CreateDirectory(path);

            //unzip
            await using (var archiveStream = File.OpenRead(archivePath))
            using (var archive = new ZipArchive(archiveStream))
            {
                archive.ExtractToDirectory(path, overwriteFiles: true);
            }
            File.Delete(archivePath);

            Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv = new KawazuConverter(path);
        }
        catch (Exception e)
        {
            RomajiStatus.Content = "罗马字文件解压错误: " + e.Message;
        }
        finally
        {
            RomajiStatus.Content =
                (Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv == null ? "请重新下载资源文件" : "可以转换");
            ButtonDownloadRomaji.IsVisible = Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv != null;
        }
    }

    private void ButtonBase_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = GetRomaji();
    }

    private void ButtonXREALIPSave_OnClick(object? sender, RoutedEventArgs e)
    {
        var value = TextBoxXREALIP.Text ?? "";
        if (string.IsNullOrEmpty(value))
            AppData.Current.LocalSettings.Remove("xRealIp");
        else
            AppData.Current.LocalSettings.Set("xRealIp", value);

        _api.Option.XRealIP = value;
    }

    private async void ButtonDownloadSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderPathAsync("选择下载目录", _setting.downloadDir) is { } path)
            _setting.downloadDir = path;
    }

    private async void ButtonSearchingSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderPathAsync("选择本地音乐目录", _setting.searchingDir) is { } path)
            _setting.searchingDir = path;
    }


    private void UIElement_OnTapped(object? sender, TappedEventArgs tappedRoutedEventArgs)
    {
        if (_elapse-- <= 0) _navigation.Navigate(typeof(TestPage));
    }


    private void ClearHistory_Click(object? sender, RoutedEventArgs e)
    {
        _ = HistoryManagement.ClearHistory();
    }


    private async void CopyDeviceCode_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            _notification.ShowMessage("无法复制设备码", "当前平台未提供剪贴板服务");
            return;
        }

        await clipboard.SetTextAsync(AppData.Current.InstallationId.ToString());
    }

    private void NBShadowDepth_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (isbyprogram) return;
        var size = (int)SliderAlbumShadowDepth.Value;
        _setting.expandedCoverShadowDepth = Math.Max(0, size);
    }


    private async void ButtonCacheSelect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderPathAsync("选择缓存目录", _setting.cacheDir) is { } path)
            _setting.cacheDir = path;
    }

    private async Task<string?> PickFolderPathAsync(string title, string currentPath)
    {
        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is not { CanPickFolder: true })
        {
            _notification.ShowMessage("无法选择目录", "当前平台未提供目录选择器");
            return null;
        }

        IStorageFolder? suggestedStartLocation = null;
        if (!string.IsNullOrWhiteSpace(currentPath) && Directory.Exists(currentPath))
            suggestedStartLocation = await storageProvider.TryGetFolderFromPathAsync(currentPath);
        suggestedStartLocation ??= await storageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Desktop);

        var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggestedStartLocation
        });
        if (folders.Count == 0)
            return null;

        var path = folders[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            _notification.ShowMessage("无法使用所选目录", "所选目录没有可访问的本地文件系统路径");
            return null;
        }

        return path;
    }
    private void StackPanel_DoubleTapped(object? sender, TappedEventArgs e)
    {
        _elapse -= 2;
        if (_elapse <= 0) AppData.Current.LocalSettings.Set("CanDownload", true);
    }

    private void DeviceInfo_RightTapped(object? sender, TappedEventArgs e)
    {
        DeviceInfo.ContextFlyout?.ShowAt(DeviceInfo);
    }

    private void RestartBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is not { } processPath)
        {
            _notification.ShowMessage("无法重启应用", "未能获取当前应用程序路径");
            return;
        }

        Process.Start(new ProcessStartInfo(processPath) { UseShellExecute = true });
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    private async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        await UpdateManager.PopupVersionCheck();
    }

    private void ComboBoxSongBr_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (isbyprogram) return;
        var selectedItem = (sender as ComboBox)?.SelectedItem as ComboBoxItem;
        _setting.audioRate = selectedItem?.Tag?.ToString() ?? _setting.audioRate;
    }

    private void ComboBoxSongDownloadBr_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (isbyprogram) return;
        var selectedItem = (sender as ComboBox)?.SelectedItem as ComboBoxItem;
        _setting.downloadAudioRate = selectedItem?.Tag?.ToString() ?? _setting.downloadAudioRate;
    }

    private void CheckCanaryChannelButton_Click(object? sender, RoutedEventArgs e)
    {
        _ = UpdateManager.GetUserCanaryChannelAvailability(canaryEmail.Text);
    }

    private void ResetPureLyricIdleColor(object? sender, RoutedEventArgs e)
    {
        _setting.pureLyricIdleColor = null;
    }

    private void ConfirmPureLyricIdleColor(object? sender, RoutedEventArgs e)
    {
        _setting.pureLyricIdleColor = PureLyricIdle.Color;
    }

    private void ResetPureLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        _setting.pureLyricFocusingColor = null;
    }

    private void ConfirmPureLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        _setting.pureLyricFocusingColor = PureLyricFocusing.Color;
    }

    private void ResetKaraokLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        _setting.karaokLyricFocusingColor = null;
    }

    private void ConfirmKaraokLyricFocusingColor(object? sender, RoutedEventArgs e)
    {
        _setting.karaokLyricFocusingColor = KaraokLyricFocusing.Color;
    }

    private void ApplyNewAcrylic()
    {
        var color = GetThemeColor("SystemRevealAltHighColor", Colors.White);
        var opacity = Math.Clamp(TintOpacitySlider.Value * TintOpacityLuminositySlider.Value, 0, 1);
        PreviewAcrylic.Fill = new SolidColorBrush(color, opacity);
    }

    private static Color GetThemeColor(object resourceKey, Color fallback)
    {
        if (Application.Current?.Resources.TryGetResource(
                resourceKey,
                Application.Current.ActualThemeVariant,
                out var resource) == true)
        {
            return resource switch
            {
                Color color => color,
                ISolidColorBrush brush => brush.Color,
                _ => fallback
            };
        }

        return fallback;
    }

    private void TintOpacity_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyNewAcrylic();
    }

    private void TintOpacityLuminosity_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyNewAcrylic();
    }

    private async void AboutRomaji_Click(object? sender, RoutedEventArgs e)
    {
        await AboutRomajiDialog.ShowAsync();
    }

    private void DisplayMaintain_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (!_displayKeepAwake.IsSupported)
            return;

        _displayKeepAwake.TrySetActive(sender is ToggleButton { IsChecked: true });
    }

    private async void BtnClearCache_Click(object? sender, RoutedEventArgs e)
    {
        await SimpleCacher.ClearAllCacheAsync();
        if (!Directory.Exists(_setting.cacheDir))
            return;

        foreach (var filePath in Directory.EnumerateFiles(_setting.cacheDir))
        {
            var extension = Path.GetExtension(filePath);
            if (extension.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                File.Delete(filePath);
        }
    }

    private void Settings_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= 800;
        Grid.SetRow(DeveloperPanel, isWide ? 0 : 1);
        Grid.SetColumn(AboutPanel, isWide ? 1 : 0);
    }

}
