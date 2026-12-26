using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HyPlayer.Platform.AppData;

namespace HyPlayer.Domain.Settings;

/// <summary>
/// Base class for one independently persisted and observable settings section.
/// </summary>
public abstract partial class SettingsBase : ObservableObject
{
    private static readonly object MissingValue = new();

    private static readonly ConcurrentDictionary<string, object> Cache = new();

    protected abstract string SectionName { get; }

    protected string GetStorageKey(string propertyName) => $"{SectionName}.{propertyName}";

    protected T GetSettings<T>(string propertyName, T defaultValue)
    {
        try
        {
            var storageKey = GetStorageKey(propertyName);
            if (Cache.TryGetValue(storageKey, out var cached))
            {
                if (ReferenceEquals(cached, MissingValue))
                    return defaultValue;

                if (cached is T typedCached)
                    return typedCached;
            }

            if (!AppData.Current.LocalSettings.TryGet<T>(storageKey, out var value))
            {
                Cache[storageKey] = MissingValue;
                return defaultValue;
            }

            Cache[storageKey] = value is null ? MissingValue : value;
            return value;
        }
        catch
        {
            return defaultValue;
        }
    }

    protected bool TryGetSettings<T>(string propertyName, out T? value)
    {
        try
        {
            var storageKey = GetStorageKey(propertyName);
            if (Cache.TryGetValue(storageKey, out var cached))
            {
                if (ReferenceEquals(cached, MissingValue))
                {
                    value = default;
                    return false;
                }

                if (cached is T typedCached)
                {
                    value = typedCached;
                    return true;
                }
            }

            if (AppData.Current.LocalSettings.TryGet<T>(storageKey, out var stored))
            {
                Cache[storageKey] = stored is null ? MissingValue : stored;
                value = stored;
                return true;
            }

            Cache[storageKey] = MissingValue;
        }
        catch
        {
            // Treat malformed settings as absent.
        }

        value = default;
        return false;
    }

    protected bool SetSettings<T>(string propertyName, T value,
        [CallerMemberName] string? notifyingPropertyName = null)
    {
        var store = AppData.Current.LocalSettings;
        var storageKey = GetStorageKey(propertyName);

        if (Cache.TryGetValue(storageKey, out var currentValue)
            && !ReferenceEquals(currentValue, MissingValue)
            && EqualityComparer<object?>.Default.Equals(currentValue, value))
            return false;

        if (value is null)
            store.Remove(storageKey);
        else
            store.Set(storageKey, value);

        Cache[storageKey] = value is null ? MissingValue : value;

        OnPropertyChanged(notifyingPropertyName);
        return true;
    }
}
