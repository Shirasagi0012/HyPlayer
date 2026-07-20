using HyPlayer.Classes;

using HyPlayer.Services.Abstractions;
using CommunityToolkit.Mvvm.DependencyInjection;
namespace HyPlayer.Classes.Settings
{
    /// <summary>
    /// Settings related to UI appearance, themes, animations, and visual effects.
    /// </summary>
    public partial class UISettings : SettingsBase
    {
        /// <summary>
        /// Theme request (Auto, Light, Dark).
        /// </summary>
        public ThemeRequest themeRequest
        {
            get => GetSettings(nameof(themeRequest), ThemeRequest.Auto);
            set
            {
                Settings.Set(nameof(themeRequest), (int)value);
            }
        }

        /// <summary>
        /// Whether expand animation is enabled.
        /// </summary>
        public bool expandAnimation
        {
            get => GetSettings(nameof(expandAnimation), true);
            set
            {
                Settings.Set(nameof(expandAnimation), value ? "true" : "false");
            }
        }

        /// <summary>
        /// Whether to force memory garbage collection.
        /// </summary>
        public bool forceMemoryGarbage
        {
            get => GetSettings(nameof(forceMemoryGarbage), false);
            set => Settings.Set(nameof(forceMemoryGarbage), value);
        }

        /// <summary>
        /// Whether to disable image loading.
        /// </summary>
        public bool noImage
        {
            get => GetSettings(nameof(noImage), false);
            set => Settings.Set(nameof(noImage), value);
        }

        /// <summary>
        /// Lyric alignment setting.
        /// </summary>
        public LyricAlignment lyricAlignment
        {
            get => GetSettings(nameof(lyricAlignment), LyricAlignment.Left);
            set
            {
                Settings.Set(nameof(lyricAlignment), (int)value);
            }
        }

        /// <summary>
        /// Lyric font size override (0 = default).
        /// </summary>
        public int lyricSize
        {
            get => GetSettings(nameof(lyricSize), 0);
            set
            {
                Settings.Set(nameof(lyricSize), value);
            }
        }

        /// <summary>
        /// Lyric color mode.
        /// </summary>
        public LyricColor lyricColor
        {
            get => GetSettings(nameof(lyricColor), LyricColor.Auto);
            set => Settings.Set(nameof(lyricColor), (int)value);
        }

        /// <summary>
        /// Color generator type for theming.
        /// </summary>
        public ColorGeneratorType ColorGeneratorType
        {
            get => GetSettings(nameof(ColorGeneratorType), ColorGeneratorType.Auto);
            set
            {
                Settings.Set(nameof(ColorGeneratorType), (int)value);
            }
        }

        /// <summary>
        /// Whether old theme is enabled.
        /// </summary>
        public bool IsOldThemeEnabled
        {
            get => GetSettings(nameof(IsOldThemeEnabled), false);
            set
            {
                Settings.Set(nameof(IsOldThemeEnabled), value);
            }
        }

        /// <summary>
        /// Expanded player background type.
        /// </summary>
        public BackgroundType expandedPlayerBackgroundType
        {
            get
            {
                var value = GetSettings(nameof(expandedPlayerBackgroundType), BackgroundType.CoverBlur);
                return value == BackgroundType.CoverTheme ? value : BackgroundType.CoverBlur;
            }
            set
            {
                Settings.Set(nameof(expandedPlayerBackgroundType), (int)(value == BackgroundType.CoverTheme ? value : BackgroundType.CoverBlur));
            }
        }

        /// <summary>
        /// Whether custom acrylic is enabled.
        /// </summary>
        public bool CustomAcrylic
        {
            get => GetSettings(nameof(CustomAcrylic), false);
            set
            {
                Settings.Set(nameof(CustomAcrylic), value);
            }
        }

        /// <summary>
        /// Custom tint opacity for acrylic.
        /// </summary>
        public double CustomTintOpacity
        {
            get
            {
                try
                {
                    if (CustomAcrylic)
                    {
                        return GetSettings(nameof(CustomTintOpacity), 3d);
                    }
                    else
                    {
                        return 0d;
                    }
                }
                catch
                {
                    return 3d;
                }
            }
            set => Settings.Set(nameof(CustomTintOpacity), value);
        }

        /// <summary>
        /// Custom tint luminosity opacity for acrylic.
        /// </summary>
        public double CustomTintLuminosityOpacity
        {
            get
            {
                try
                {
                    if (CustomAcrylic)
                    {
                        return GetSettings(nameof(CustomTintLuminosityOpacity), 3d);
                    }
                    else
                    {
                        return 0d;
                    }
                }
                catch
                {
                    return 3d;
                }
            }
            set => Settings.Set(nameof(CustomTintLuminosityOpacity), value);
        }

        /// <summary>
        /// Whether acrylic background is enabled.
        /// </summary>
        public bool acrylicBackgroundStatus
        {
            get => GetSettings(nameof(acrylicBackgroundStatus), false);
            set
            {
                Settings.Set(nameof(acrylicBackgroundStatus), value);
            }
        }

        /// <summary>
        /// Whether the Stage 1 static acrylic fallback is available.
        /// </summary>
        public static bool acrylicAvailabiliity => true;

        /// <summary>
        /// Whether album cover rotates during playback.
        /// </summary>
        public bool albumRotate
        {
            get => GetSettings(nameof(albumRotate), false);
            set
            {
                Settings.Set(nameof(albumRotate), value);
                if (value) albumRound = true;
            }
        }

        /// <summary>
        /// Whether album cover is displayed as round.
        /// </summary>
        public bool albumRound
        {
            get => GetSettings(nameof(albumRound), false);
            set
            {
                Settings.Set(nameof(albumRound), value);
                if (!value) albumRotate = false;
            }
        }

        /// <summary>
        /// Album border length.
        /// </summary>
        public int albumBorderLength
        {
            get => GetSettings(nameof(albumBorderLength), 0);
            set => Settings.Set(nameof(albumBorderLength), value);
        }

        /// <summary>
        /// Whether expanded player uses acrylic.
        /// </summary>
        public bool expandedUseAcrylic
        {
            get => GetSettings(nameof(expandedUseAcrylic), true);
            set => Settings.Set(nameof(expandedUseAcrylic), value);
        }

        /// <summary>
        /// Whether playbar background has breath animation.
        /// </summary>
        public bool playbarBackgroundBreath
        {
            get => GetSettings(nameof(playbarBackgroundBreath), false);
            set => Settings.Set(nameof(playbarBackgroundBreath), value);
        }

        /// <summary>
        /// Whether playbar background uses acrylic.
        /// </summary>
        public bool playbarBackgroundAcrylic
        {
            get => GetSettings(nameof(playbarBackgroundAcrylic), false);
            set
            {
                Settings.Set(nameof(playbarBackgroundAcrylic), value);
            }
        }

        /// <summary>
        /// Whether expanded album has breath animation.
        /// </summary>
        public bool expandAlbumBreath
        {
            get => GetSettings(nameof(expandAlbumBreath), false);
            set => Settings.Set(nameof(expandAlbumBreath), value);
        }

        /// <summary>
        /// Whether list header uses acrylic blur.
        /// </summary>
        public bool listHeaderAcrylicBlur
        {
            get => GetSettings(nameof(listHeaderAcrylicBlur), true);
            set => Settings.Set(nameof(listHeaderAcrylicBlur), value);
        }

        /// <summary>
        /// Whether list item background uses acrylic blur.
        /// </summary>
        public bool itemOfListBackgroundAcrylicBlur
        {
            get => GetSettings(nameof(itemOfListBackgroundAcrylicBlur), false);
            set => Settings.Set(nameof(itemOfListBackgroundAcrylicBlur), value);
        }

        /// <summary>
        /// Whether playbar buttons are transparent.
        /// </summary>
        public bool playbarButtonsTransparent
        {
            get => GetSettings(nameof(playbarButtonsTransparent), true);
            set
            {
                Settings.Set(nameof(playbarButtonsTransparent), value);
            }
        }

        /// <summary>
        /// Whether playbar background has elay effect.
        /// </summary>
        public bool playbarBackgroundElay
        {
            get => GetSettings(nameof(playbarBackgroundElay), false);
            set
            {
                Settings.Set(nameof(playbarBackgroundElay), value);
            }
        }

        /// <summary>
        /// Whether play button uses accent color.
        /// </summary>
        public bool playButtonAccentColor
        {
            get => GetSettings(nameof(playButtonAccentColor), false);
            set
            {
                Settings.Set(nameof(playButtonAccentColor), value);
            }
        }

        /// <summary>
        /// Whether expanded player shows full cover.
        /// </summary>
        public bool expandedPlayerFullCover
        {
            get => GetSettings(nameof(expandedPlayerFullCover), false);
            set
            {
                Settings.Set(nameof(expandedPlayerFullCover), value);
            }
        }

        /// <summary>
        /// Expanded cover shadow depth.
        /// </summary>
        public int expandedCoverShadowDepth
        {
            get => GetSettings(nameof(expandedCoverShadowDepth), 4);
            set
            {
                Settings.Set(nameof(expandedCoverShadowDepth), value);
            }
        }

        /// <summary>
        /// Whether title bar immerse mode is enabled.
        /// </summary>
        public bool EnableTitleBarImmerse
        {
            get => GetSettings("enableTitleBarImmerse", true);
            set
            {
                Settings.Set("enableTitleBarImmerse", value);
            }
        }

        /// <summary>
        /// Whether compact player page blur is enabled.
        /// </summary>
        public bool CompactPlayerPageBlurStatus
        {
            get => GetSettings(nameof(CompactPlayerPageBlurStatus), false);
            set
            {
                Settings.Set(nameof(CompactPlayerPageBlurStatus), value);
            }
        }

        /// <summary>
        /// Whether not-clear mode is enabled.
        /// </summary>
        public bool notClearMode
        {
            get => GetSettings(nameof(notClearMode), true);
            set
            {
                Settings.Set(nameof(notClearMode), value);
            }
        }

        /// <summary>
        /// Whether playbar auto-hides.
        /// </summary>
        public bool AutoHidePlaybar
        {
            get => GetSettings(nameof(AutoHidePlaybar), false);
            set
            {
                Settings.Set(nameof(AutoHidePlaybar), value);
            }
        }

        /// <summary>
        /// Auto-hide playbar timeout in seconds.
        /// </summary>
        public int AutoHidePlaybarTime
        {
            get => GetSettings(nameof(AutoHidePlaybarTime), 3);
            set
            {
                Settings.Set(nameof(AutoHidePlaybarTime), value);
                Ioc.Default.GetRequiredService<IUIStateService>().PlaybarSecondCounter = 0;
            }
        }

        /// <summary>
        /// Whether playbar has margin.
        /// </summary>
        public bool playBarMargin
        {
            get => GetSettings(nameof(playBarMargin), true);
            set
            {
                Settings.Set(nameof(playBarMargin), value);
            }
        }

        /// <summary>
        /// Whether to display shuffled list.
        /// </summary>
        public bool displayShuffledList
        {
            get => GetSettings(nameof(displayShuffledList), true);
            set
            {
                Settings.Set(nameof(displayShuffledList), value);
            }
        }

        /// <summary>
        /// Whether to display maintenance info.
        /// </summary>
        public bool displayMaintain
        {
            get => GetSettings(nameof(displayMaintain), false);
            set
            {
                Settings.Set(nameof(displayMaintain), value);
            }
        }

        /// <summary>
        /// Whether touch gesture actions are enabled.
        /// </summary>
        public bool enableTouchGestureAction
        {
            get => GetSettings(nameof(enableTouchGestureAction), false);
            set => Settings.Set(nameof(enableTouchGestureAction), value);
        }

        /// <summary>
        /// Gesture mode.
        /// </summary>
        public GestureMode gestureMode
        {
            get => GetSettings(nameof(gestureMode), GestureMode.Basic);
            set => Settings.Set(nameof(gestureMode), (int)value);
        }

        /// <summary>
        /// Whether animation adapts to BPM.
        /// </summary>
        public bool animationAdaptBPM
        {
            get => GetSettings(nameof(animationAdaptBPM), false);
            set
            {
                Settings.Set(nameof(animationAdaptBPM), value);
            }
        }

        /// <summary>
        /// Whether gentle BPM animation is enabled.
        /// </summary>
        public bool gentleBPMAnimation
        {
            get => GetSettings(nameof(gentleBPMAnimation), false);
            set
            {
                Settings.Set(nameof(gentleBPMAnimation), value);
            }
        }

        /// <summary>
        /// Whether popup notifications are disabled.
        /// </summary>
        public bool DisablePopUp
        {
            get => GetSettings(nameof(DisablePopUp), false);
            set => Settings.Set(nameof(DisablePopUp), value);
        }

        /// <summary>
        /// Whether canary channel is available.
        /// </summary>
        public bool canaryChannelAvailability
        {
            get => GetSettings(nameof(canaryChannelAvailability), false);
            set
            {
                Settings.Set(nameof(canaryChannelAvailability), value);
            }
        }

        /// <summary>
        /// Whether local progressive loading is enabled.
        /// </summary>
        public bool localProgressiveLoad
        {
            get => GetSettings(nameof(localProgressiveLoad), false);
            set
            {
                Settings.Set(nameof(localProgressiveLoad), value);
            }
        }

        /// <summary>
        /// Update source channel.
        /// </summary>
        public UpdateSource UpdateSource
        {
            get => GetSettings(nameof(UpdateSource), UpdateSource.Release);
            set
            {
                Settings.Set(nameof(UpdateSource), (int)value);
            }
        }
    }
}
