using CommunityToolkit.Mvvm.DependencyInjection;
using Avalonia.Media;
using HyPlayer.Classes;
using HyPlayer.Classes.Settings;
using HyPlayer.NeteaseApi;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;
using HyPlayer.Services.Playback;
using HyPlayer.UWP.Chopin;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HyPlayerUISettings = HyPlayer.Classes.Settings.UISettings;

namespace HyPlayer
{
    public partial class Setting : INotifyPropertyChanged
    {
        private static ISettingsStore Settings => AppData.Current.LocalSettings;

        /// <summary>
        /// Playback-related settings.
        /// </summary>
        public PlaybackSettings Playback { get; } = new PlaybackSettings();

        /// <summary>
        /// UI appearance settings (theme, acrylic, animations, etc.).
        /// </summary>
        public HyPlayerUISettings UI { get; } = new HyPlayerUISettings();

        /// <summary>
        /// API and network settings (proxy, HTTP, caching, etc.).
        /// </summary>
        public ApiSettings Api { get; } = new ApiSettings();

        /// <summary>
        /// Lyric display and rendering settings.
        /// </summary>
        public LyricSettings Lyric { get; } = new LyricSettings();

        // ===================================================================
        // Pass-through delegates — preserves the original public API.
        // All existing consumers continue to work without changes.
        // ===================================================================

        // --- PlaybackSettings delegates ---

        public int Volume { get => Playback.Volume; set { Playback.Volume = value; OnPropertyChanged(); } }
        public string audioRate { get => Playback.audioRate; set { Playback.audioRate = value; OnPropertyChanged(); } }
        public bool enableCache { get => Playback.enableCache; set { Playback.enableCache = value; OnPropertyChanged(); } }
        public string cacheDir { get => Playback.cacheDir; set { Playback.cacheDir = value; OnPropertyChanged(); } }
        public string ActiveStrategyId { get => Playback.ActiveStrategyId; set { Playback.ActiveStrategyId = value; OnPropertyChanged(); } }

        // --- UISettings delegates ---

        public ThemeRequest themeRequest { get => UI.themeRequest; set { UI.themeRequest = value; OnPropertyChanged(); } }
        public bool expandAnimation { get => UI.expandAnimation; set { UI.expandAnimation = value; OnPropertyChanged(); } }
        public bool forceMemoryGarbage { get => UI.forceMemoryGarbage; set { UI.forceMemoryGarbage = value; OnPropertyChanged(); } }
        public bool noImage { get => UI.noImage; set { UI.noImage = value; OnPropertyChanged(); } }
        public LyricAlignment lyricAlignment { get => UI.lyricAlignment; set { UI.lyricAlignment = value; OnPropertyChanged(); } }
        public int lyricSize { get => UI.lyricSize; set { UI.lyricSize = value; OnPropertyChanged(); } }
        public LyricColor lyricColor { get => UI.lyricColor; set { UI.lyricColor = value; OnPropertyChanged(); } }
        public ColorGeneratorType ColorGeneratorType => HyPlayer.Classes.ColorGeneratorType.Auto;
        public bool IsOldThemeEnabled { get => UI.IsOldThemeEnabled; set { UI.IsOldThemeEnabled = value; OnPropertyChanged(); } }
        public BackgroundType expandedPlayerBackgroundType { get => UI.expandedPlayerBackgroundType; set { UI.expandedPlayerBackgroundType = value; OnPropertyChanged(); } }
        public bool CustomAcrylic { get => UI.CustomAcrylic; set { UI.CustomAcrylic = value; OnPropertyChanged(); } }
        public double CustomTintOpacity { get => UI.CustomTintOpacity; set { UI.CustomTintOpacity = value; OnPropertyChanged(); } }
        public double CustomTintLuminosityOpacity { get => UI.CustomTintLuminosityOpacity; set { UI.CustomTintLuminosityOpacity = value; OnPropertyChanged(); } }
        public bool acrylicBackgroundStatus { get => UI.acrylicBackgroundStatus; set { UI.acrylicBackgroundStatus = value; OnPropertyChanged(); } }
        public static bool acrylicAvailabiliity => HyPlayerUISettings.acrylicAvailabiliity;
        public bool albumRotate { get => UI.albumRotate; set { UI.albumRotate = value; OnPropertyChanged(); } }
        public bool albumRound { get => UI.albumRound; set { UI.albumRound = value; OnPropertyChanged(); } }
        public int albumBorderLength { get => UI.albumBorderLength; set { UI.albumBorderLength = value; OnPropertyChanged(); } }
        public bool expandedUseAcrylic => false;
        public bool playbarBackgroundBreath => false;
        public bool playbarBackgroundAcrylic { get => UI.playbarBackgroundAcrylic; set { UI.playbarBackgroundAcrylic = value; OnPropertyChanged(); } }
        public bool expandAlbumBreath => false;
        public bool listHeaderAcrylicBlur => false;
        public bool itemOfListBackgroundAcrylicBlur => false;
        public bool playbarButtonsTransparent { get => UI.playbarButtonsTransparent; set { UI.playbarButtonsTransparent = value; OnPropertyChanged(); } }
        public bool playbarBackgroundElay { get => UI.playbarBackgroundElay; set { UI.playbarBackgroundElay = value; OnPropertyChanged(); } }
        public bool playButtonAccentColor { get => UI.playButtonAccentColor; set { UI.playButtonAccentColor = value; OnPropertyChanged(); } }
        public bool expandedPlayerFullCover { get => UI.expandedPlayerFullCover; set { UI.expandedPlayerFullCover = value; OnPropertyChanged(); } }
        public int expandedCoverShadowDepth { get => UI.expandedCoverShadowDepth; set { UI.expandedCoverShadowDepth = value; OnPropertyChanged(); } }
        public bool EnableTitleBarImmerse { get => UI.EnableTitleBarImmerse; set { UI.EnableTitleBarImmerse = value; OnPropertyChanged(); } }
        public bool CompactPlayerPageBlurStatus { get => UI.CompactPlayerPageBlurStatus; set { UI.CompactPlayerPageBlurStatus = value; OnPropertyChanged(); } }
        public bool notClearMode { get => UI.notClearMode; set { UI.notClearMode = value; OnPropertyChanged(); } }
        public bool AutoHidePlaybar { get => UI.AutoHidePlaybar; set { UI.AutoHidePlaybar = value; OnPropertyChanged(); } }
        public int AutoHidePlaybarTime { get => UI.AutoHidePlaybarTime; set { UI.AutoHidePlaybarTime = value; OnPropertyChanged(); } }
        public bool playBarMargin { get => UI.playBarMargin; set { UI.playBarMargin = value; OnPropertyChanged(); } }
        public bool displayShuffledList { get => UI.displayShuffledList; set { UI.displayShuffledList = value; OnPropertyChanged(); } }
        public bool displayMaintain { get => UI.displayMaintain; set { UI.displayMaintain = value; OnPropertyChanged(); } }
        public bool enableTouchGestureAction => false;
        public GestureMode gestureMode => GestureMode.Basic;
        public bool animationAdaptBPM => false;
        public bool gentleBPMAnimation => false;
        public bool DisablePopUp { get => UI.DisablePopUp; set { UI.DisablePopUp = value; OnPropertyChanged(); } }
        public bool canaryChannelAvailability { get => UI.canaryChannelAvailability; set { UI.canaryChannelAvailability = value; OnPropertyChanged(); } }
        public bool localProgressiveLoad { get => UI.localProgressiveLoad; set { UI.localProgressiveLoad = value; OnPropertyChanged(); } }
        public UpdateSource UpdateSource { get => UI.UpdateSource; set { UI.UpdateSource = value; OnPropertyChanged(); } }

        // --- ApiSettings delegates ---

        public bool EnableProxy { get => Api.EnableProxy; set { Api.EnableProxy = value; OnPropertyChanged(); } }
        public AdditionalParameters ApiAdditionalParameters { get => Api.ApiAdditionalParameters; set { Api.ApiAdditionalParameters = value; OnPropertyChanged(); } }
        public bool UseHttp { get => Api.UseHttp; set { Api.UseHttp = value; OnPropertyChanged(); } }
        public bool UseHttpWhenGettingSongs { get => Api.UseHttpWhenGettingSongs; set { Api.UseHttpWhenGettingSongs = value; OnPropertyChanged(); } }
        public bool EnableCheckTokenApi { get => Api.EnableCheckTokenApi; set { Api.EnableCheckTokenApi = value; OnPropertyChanged(); } }
        public bool enableApiCache { get => Api.enableApiCache; set { Api.enableApiCache = value; OnPropertyChanged(); } }
        public bool songUrlLazyGet { get => Api.songUrlLazyGet; set { Api.songUrlLazyGet = value; OnPropertyChanged(); } }
        public bool greedlyLoadPlayContainerItems { get => Api.greedlyLoadPlayContainerItems; set { Api.greedlyLoadPlayContainerItems = value; OnPropertyChanged(); } }
        public bool AutoAddGreedilyLoadedSongsToPlayList { get => Api.AutoAddGreedilyLoadedSongsToPlayList; set { Api.AutoAddGreedilyLoadedSongsToPlayList = value; OnPropertyChanged(); } }
        public bool jumpVipSongPlaying { get => Api.jumpVipSongPlaying; set { Api.jumpVipSongPlaying = value; OnPropertyChanged(); } }
        public bool jumpVipSongDownloading { get => Api.jumpVipSongDownloading; set { Api.jumpVipSongDownloading = value; OnPropertyChanged(); } }

        // --- LyricSettings delegates ---

        public RomajiSource LyricRomajiSource { get => Lyric.LyricRomajiSource; set { Lyric.LyricRomajiSource = value; OnPropertyChanged(); } }
        public bool highPreciseLyricTimer { get => Lyric.highPreciseLyricTimer; set { Lyric.highPreciseLyricTimer = value; OnPropertyChanged(); } }
        public bool karaokLyric { get => Lyric.karaokLyric; set { Lyric.karaokLyric = value; OnPropertyChanged(); } }
        public bool showComposerInLyric { get => Lyric.showComposerInLyric; set { Lyric.showComposerInLyric = value; OnPropertyChanged(); } }
        public bool downloadLyric { get => Lyric.downloadLyric; set { Lyric.downloadLyric = value; OnPropertyChanged(); } }
        public bool downloadTranslation { get => Lyric.downloadTranslation; set { Lyric.downloadTranslation = value; OnPropertyChanged(); } }
        public bool MigrateLyrics { get => Lyric.MigrateLyrics; set { Lyric.MigrateLyrics = value; OnPropertyChanged(); } }
        public bool OptimizeLyric { get => Lyric.OptimizeLyric; set { Lyric.OptimizeLyric = value; OnPropertyChanged(); } }
        public int lyricScaleSize { get => Lyric.lyricScaleSize; set { Lyric.lyricScaleSize = value; OnPropertyChanged(); } }
        public string lyricFontFamily { get => Lyric.lyricFontFamily; set { Lyric.lyricFontFamily = value; OnPropertyChanged(); } }
        public int lyricLineSpacing { get => Lyric.lyricLineSpacing; set { Lyric.lyricLineSpacing = value; OnPropertyChanged(); } }
        public int translationSize { get => Lyric.translationSize; set { Lyric.translationSize = value; OnPropertyChanged(); } }
        public int romajiSize { get => Lyric.romajiSize; set { Lyric.romajiSize = value; OnPropertyChanged(); } }
        public int lyricPaddingTopRatio { get => Lyric.lyricPaddingTopRatio; set { Lyric.lyricPaddingTopRatio = value; OnPropertyChanged(); } }
        public bool enableAmllTtmlDb { get => Lyric.enableAmllTtmlDb; set { Lyric.enableAmllTtmlDb = value; OnPropertyChanged(); } }
        public string amllTtmlMirrorUrl { get => Lyric.amllTtmlMirrorUrl; set { Lyric.amllTtmlMirrorUrl = value; OnPropertyChanged(); } }
        public int lyricRenderWidthRatio { get => Lyric.lyricRenderWidthRatio; set { Lyric.lyricRenderWidthRatio = value; OnPropertyChanged(); } }
#nullable enable
        public Color? pureLyricIdleColor { get => Lyric.pureLyricIdleColor; set { Lyric.pureLyricIdleColor = value; OnPropertyChanged(); } }
        public Color? pureLyricFocusingColor { get => Lyric.pureLyricFocusingColor; set { Lyric.pureLyricFocusingColor = value; OnPropertyChanged(); } }
        public Color? karaokLyricFocusingColor { get => Lyric.karaokLyricFocusingColor; set { Lyric.karaokLyricFocusingColor = value; OnPropertyChanged(); } }
#nullable restore
        public bool IsolationFullThrottle => false;
        public double IsolationFPS => 60d;
        public float IsolationScale => 1f;
        public bool IsolationLightWave => false;
        public bool ImpressionistLABSpace => true;
        public bool ImpressionistIgnoreWhite => true;
        public bool ImpressionistUseKMeansPP => true;

        // ===================================================================
        // Properties that remain directly on Setting (not grouped)
        // ===================================================================

        public bool writedownloadFileInfo
        {
            get => GetSettings(nameof(writedownloadFileInfo), true);
            set
            {
                Settings.Set(nameof(writedownloadFileInfo), value);
                OnPropertyChanged();
            }
        }

        public string downloadDir
        {
            get => GetSettings(nameof(downloadDir), GetDefaultDownloadDirectory());
            set
            {
                Settings.Set(nameof(downloadDir), value);
                OnPropertyChanged();
            }
        }

        public string downloadAudioRate
        {
            get => GetSettings(nameof(downloadAudioRate), "hires");
            set
            {
                Settings.Set(nameof(downloadAudioRate), value);
                OnPropertyChanged();
            }
        }

        public string searchingDir
        {
            get
            {
                try
                {
                    return GetSettings(nameof(searchingDir), downloadDir);
                }
                catch
                {
                    return AppData.Current.GetRootPath(AppDataArea.Cache);
                }
            }
            set
            {
                Settings.Set(nameof(searchingDir), value);
                OnPropertyChanged();
            }
        }

        public List<string> scanLocalFolder
        {
            get
            {
                var folders = GetSettings(nameof(scanLocalFolder), GetMusicDirectory());
                return [.. folders.Split("\r\n")];
            }
            set
            {
                Settings.Set(nameof(scanLocalFolder), string.Join("\r\n", value));
                OnPropertyChanged();
            }
        }

        public bool advancedMusicHistoryStorage
        {
            get => GetSettings(nameof(advancedMusicHistoryStorage), true);
            set
            {
                Settings.Set(nameof(advancedMusicHistoryStorage), value);
                OnPropertyChanged();
            }
        }

        // ===================================================================
        // Static methods
        // ===================================================================

        public static bool SaveCookies()
        {
            var container = Settings.GetOrCreateContainer("LoginedUser");
            container.Clear();
            foreach (var item in Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>().Option.Cookies)
            {
                container.Set(item.Key, item.Value);
            }
            return true;
        }

        public static bool LoadCookies()
        {
            if (Settings.TryGetContainer("LoginedUser", out var container))
            {
                if (container.Keys.Count == 0)
                {
                    return false;
                }
                else
                {
                    foreach (var key in container.Keys)
                    {
                        if (container.TryGet<string>(key, out var value))
                            Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>().Option.Cookies.Add(key, value);
                    }

                    return true;
                }
            }
            else
            {
                return false;
            }
        }

        // ===================================================================
        // INotifyPropertyChanged infrastructure
        // ===================================================================

#nullable enable
        public event PropertyChangedEventHandler? PropertyChanged;
#nullable restore
        public async void OnPropertyChanged([CallerMemberName] string propertyName = "")
        {
            try
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)); ;
            }
            catch
            {
                // ignore
            }
        }

        public static T GetSettings<T>(string propertyName, T defaultValue)
        {
            return Settings.Get(propertyName, defaultValue);
        }

        private static string GetDefaultDownloadDirectory()
        {
            var musicDirectory = GetMusicDirectory();
            if (string.IsNullOrWhiteSpace(musicDirectory))
                return AppData.Current.GetRootPath(AppDataArea.Cache);

            try
            {
                var downloadDirectory = Path.Combine(musicDirectory, nameof(HyPlayer));
                Directory.CreateDirectory(downloadDirectory);
                return downloadDirectory;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return AppData.Current.GetRootPath(AppDataArea.Cache);
            }
        }

        private static string GetMusicDirectory()
        {
            var path = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            return string.IsNullOrWhiteSpace(path)
                ? AppData.Current.GetRootPath(AppDataArea.Local)
                : path;
        }
    }
}
