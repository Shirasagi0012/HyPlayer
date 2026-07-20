using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;

namespace HyPlayer.Classes.Settings
{
    /// <summary>
    /// Settings related to basic audio playback and caching.
    /// </summary>
    public partial class PlaybackSettings : SettingsBase
    {
        /// <summary>
        /// Playback volume (0-100).
        /// </summary>
        public int Volume
        {
            get
            {
                try
                {
                    return GetSettings(nameof(Volume), 50);
                }
                catch
                {
                    return 50;
                }
            }
            set => Settings.Set(nameof(Volume), value);
        }

        /// <summary>
        /// Audio quality rate (e.g. "exhigh", "hires").
        /// </summary>
        public string audioRate
        {
            get => GetSettings(nameof(audioRate), "exhigh");
            set
            {
                Settings.Set(nameof(audioRate), value);
            }
        }

        /// <summary>
        /// Whether audio caching is enabled.
        /// </summary>
        public bool enableCache
        {
            get => GetSettings(nameof(enableCache), true);
            set
            {
                Settings.Set(nameof(enableCache), value);
            }
        }

        /// <summary>
        /// Cache directory path.
        /// </summary>
        public string cacheDir
        {
            get
            {
                try
                {
                    return GetSettings(nameof(cacheDir), AppData.Current.GetRootPath(AppDataArea.Cache));
                }
                catch
                {
                    return AppData.Current.GetRootPath(AppDataArea.Cache);
                }
            }
            set
            {
                Settings.Set(nameof(cacheDir), value);
            }
        }

        /// <summary>
        /// Current playback strategy identifier (seq/sgl/shn).
        /// </summary>
        public string ActiveStrategyId
        {
            get => GetSettings(nameof(ActiveStrategyId), "seq");
            set
            {
                Settings.Set(nameof(ActiveStrategyId), value);
            }
        }
    }
}
