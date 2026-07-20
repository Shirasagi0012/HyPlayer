using Avalonia.Media;
using HyPlayer.Classes;
using HyPlayer.UWP.Chopin;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Classes.Settings
{
    /// <summary>
    /// Settings related to lyric display, rendering, and behavior.
    /// </summary>
    public partial class LyricSettings : SettingsBase
    {
        /// <summary>
        /// Romaji source for lyric transliteration.
        /// </summary>
        public RomajiSource LyricRomajiSource
        {
            get => GetSettings(nameof(LyricRomajiSource), RomajiSource.None);
            set
            {
                Settings.Set(nameof(LyricRomajiSource), (int)value);
            }
        }

        /// <summary>
        /// Whether high-precision lyric timer is enabled.
        /// </summary>
        public bool highPreciseLyricTimer
        {
            get => GetSettings(nameof(highPreciseLyricTimer), false);
            set => Settings.Set(nameof(highPreciseLyricTimer), value);
        }

        /// <summary>
        /// Whether karaoke lyric mode is enabled.
        /// </summary>
        public bool karaokLyric
        {
            get => GetSettings(nameof(karaokLyric), true);
            set
            {
                Settings.Set(nameof(karaokLyric), value);
            }
        }

        /// <summary>
        /// Whether to show composer info in lyrics.
        /// </summary>
        public bool showComposerInLyric
        {
            get => GetSettings(nameof(showComposerInLyric), true);
            set
            {
                Settings.Set(nameof(showComposerInLyric), value);
            }
        }

        /// <summary>
        /// Whether to download lyrics.
        /// </summary>
        public bool downloadLyric
        {
            get => GetSettings(nameof(downloadLyric), true);
            set
            {
                Settings.Set(nameof(downloadLyric), value);
            }
        }

        /// <summary>
        /// Whether to download translations.
        /// </summary>
        public bool downloadTranslation
        {
            get => GetSettings(nameof(downloadTranslation), true);
            set
            {
                Settings.Set(nameof(downloadTranslation), value);
            }
        }

        /// <summary>
        /// Whether to migrate lyrics format.
        /// </summary>
        public bool MigrateLyrics
        {
            get => GetSettings(nameof(MigrateLyrics), false);
            set
            {
                Settings.Set(nameof(MigrateLyrics), value);
            }
        }

        /// <summary>
        /// Whether to optimize lyric display.
        /// </summary>
        public bool OptimizeLyric
        {
            get => GetSettings(nameof(OptimizeLyric), false);
            set
            {
                Settings.Set(nameof(OptimizeLyric), value);
            }
        }

        /// <summary>
        /// Lyric scale size.
        /// </summary>
        public int lyricScaleSize
        {
            get => GetSettings(nameof(lyricScaleSize), 3);
            set
            {
                Settings.Set(nameof(lyricScaleSize), value);
            }
        }

        /// <summary>
        /// Lyric font family.
        /// </summary>
        public string lyricFontFamily
        {
            get => GetSettings(nameof(lyricFontFamily), "Microsoft YaHei UI");
            set
            {
                if (string.IsNullOrWhiteSpace(value))
                    return;

                Settings.Set(nameof(lyricFontFamily), value);
            }
        }

        /// <summary>
        /// Lyric line spacing.
        /// </summary>
        public int lyricLineSpacing
        {
            get => GetSettings(nameof(lyricLineSpacing), 0);
            set
            {
                Settings.Set(nameof(lyricLineSpacing), value);
            }
        }

        /// <summary>
        /// Translation font size.
        /// </summary>
        public int translationSize
        {
            get => GetSettings(nameof(translationSize), 0);
            set
            {
                Settings.Set(nameof(translationSize), value);
            }
        }

        /// <summary>
        /// Romaji font size.
        /// </summary>
        public int romajiSize
        {
            get => GetSettings(nameof(romajiSize), 15);
            set
            {
                Settings.Set(nameof(romajiSize), value);
            }
        }

        /// <summary>
        /// Lyric padding top ratio.
        /// </summary>
        public int lyricPaddingTopRatio
        {
            get => GetSettings(nameof(lyricPaddingTopRatio), 30);
            set
            {
                Settings.Set(nameof(lyricPaddingTopRatio), value);
            }
        }

        /// <summary>
        /// Whether AMLL TTML database is enabled.
        /// </summary>
        public bool enableAmllTtmlDb
        {
            get => GetSettings(nameof(enableAmllTtmlDb), false);
            set
            {
                Settings.Set(nameof(enableAmllTtmlDb), value);
            }
        }

        /// <summary>
        /// AMLL TTML mirror URL.
        /// </summary>
        public string amllTtmlMirrorUrl
        {
            get => GetSettings(nameof(amllTtmlMirrorUrl), "https://gcore.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/ncm-lyrics/[NCM_ID].ttml");
            set
            {
                Settings.Set(nameof(amllTtmlMirrorUrl), value);
            }
        }

        /// <summary>
        /// Lyric render width ratio.
        /// </summary>
        public int lyricRenderWidthRatio
        {
            get => GetSettings(nameof(lyricRenderWidthRatio), 80);
            set
            {
                Settings.Set(nameof(lyricRenderWidthRatio), value);
            }
        }

#nullable enable
        /// <summary>
        /// Pure lyric idle color override.
        /// </summary>
        public Color? pureLyricIdleColor
        {
            get
            {
                var bytes = GetSettings<byte[]?>(nameof(pureLyricIdleColor), null);
                return bytes == null ? null : Color.FromArgb(bytes[0], bytes[1], bytes[2], bytes[3]);
            }
            set
            {
                if (value.HasValue)
                    Settings.Set(nameof(pureLyricIdleColor), new[]
                        { value.Value.A, value.Value.R, value.Value.G, value.Value.B });
                else Settings.Remove(nameof(pureLyricIdleColor));
            }
        }

        /// <summary>
        /// Pure lyric focusing color override.
        /// </summary>
        public Color? pureLyricFocusingColor
        {
            get
            {
                var bytes = GetSettings<byte[]?>(nameof(pureLyricFocusingColor), null);
                return bytes == null ? null : Color.FromArgb(bytes[0], bytes[1], bytes[2], bytes[3]);
            }
            set
            {
                if (value.HasValue)
                    Settings.Set(nameof(pureLyricFocusingColor), new[]
                        { value.Value.A, value.Value.R, value.Value.G, value.Value.B });
                else Settings.Remove(nameof(pureLyricFocusingColor));
            }
        }

        /// <summary>
        /// Karaoke lyric focusing color override.
        /// </summary>
        public Color? karaokLyricFocusingColor
        {
            get
            {
                var bytes = GetSettings<byte[]?>(nameof(karaokLyricFocusingColor), null);
                return bytes == null ? null : Color.FromArgb(bytes[0], bytes[1], bytes[2], bytes[3]);
            }
            set
            {
                if (value.HasValue)
                    Settings.Set(nameof(karaokLyricFocusingColor), new[]
                        { value.Value.A, value.Value.R, value.Value.G, value.Value.B });
                else Settings.Remove(nameof(karaokLyricFocusingColor));
            }
        }
#nullable restore

        /// <summary>
        /// Whether Isolation full throttle mode is enabled.
        /// </summary>
        public bool IsolationFullThrottle
        {
            get => GetSettings(nameof(IsolationFullThrottle), true);
            set
            {
                Settings.Set(nameof(IsolationFullThrottle), value);
            }
        }

        /// <summary>
        /// Isolation FPS (minimum 60).
        /// </summary>
        public double IsolationFPS
        {
            get => System.Math.Max(GetSettings(nameof(IsolationFPS), 60d), 60d);
            set
            {
                Settings.Set(nameof(IsolationFPS), value);
            }
        }

        /// <summary>
        /// Isolation scale factor.
        /// </summary>
        public float IsolationScale
        {
            get => GetSettings(nameof(IsolationScale), 1f);
            set
            {
                Settings.Set(nameof(IsolationScale), value);
            }
        }

        /// <summary>
        /// Whether Isolation light wave effect is enabled.
        /// </summary>
        public bool IsolationLightWave
        {
            get => GetSettings(nameof(IsolationLightWave), false);
            set
            {
                Settings.Set(nameof(IsolationLightWave), value);
            }
        }

        /// <summary>
        /// Whether Impressionist uses LAB color space.
        /// </summary>
        public bool ImpressionistLABSpace
        {
            get => GetSettings(nameof(ImpressionistLABSpace), true);
            set
            {
                Settings.Set(nameof(ImpressionistLABSpace), value);
            }
        }

        /// <summary>
        /// Whether Impressionist ignores white colors.
        /// </summary>
        public bool ImpressionistIgnoreWhite
        {
            get => GetSettings(nameof(ImpressionistIgnoreWhite), true);
            set
            {
                Settings.Set(nameof(ImpressionistIgnoreWhite), value);
            }
        }

        /// <summary>
        /// Whether Impressionist uses KMeans++ algorithm.
        /// </summary>
        public bool ImpressionistUseKMeansPP
        {
            get => GetSettings(nameof(ImpressionistUseKMeansPP), true);
            set
            {
                Settings.Set(nameof(ImpressionistUseKMeansPP), value);
            }
        }
    }
}
