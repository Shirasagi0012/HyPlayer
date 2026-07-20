using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;

namespace HyPlayer.Classes.Settings
{
    /// <summary>
    /// Base class for sub-settings groups providing shared storage and notification infrastructure.
    /// </summary>
    public abstract class SettingsBase
    {
        protected static ISettingsStore Settings => AppData.Current.LocalSettings;

        public static T GetSettings<T>(string propertyName, T defaultValue)
        {
            return Settings.Get(propertyName, defaultValue);
        }
    }
}
