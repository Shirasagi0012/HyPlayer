using System;
using System.Collections.Generic;
using HyPlayer.Platform.AppData;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Lyrics.Services;

public enum LyricSourceKind
{
    Auto,
    Own,
    Amll,
    Kugou,
    Lrclib
}

public enum LyricSourceState
{
    Available,
    Unavailable,
    Disabled
}

public sealed record LyricSourceOption(LyricSourceKind Kind, LyricSourceState State, bool WordLevel);

public sealed class LyricSourcePreferences
{
    private const string ContainerName = "LyricSourceChoices";
    private readonly IDictionary<string, object>? _values;

    public LyricSourcePreferences() { }

    internal LyricSourcePreferences(IDictionary<string, object> values) => _values = values;

    public LyricSourceKind Get(SingleSongBase item)
    {
        var key = Key(item);
        if (_values is not null)
        {
            return _values.TryGetValue(key, out var value) && value is string text &&
                   Enum.TryParse<LyricSourceKind>(text, out var kind)
                ? kind
                : LyricSourceKind.Auto;
        }

        if (AppData.Current.LocalSettings.TryGetContainer(ContainerName, out var container)
            && container.TryGet<string>(key, out var stored)
            && Enum.TryParse<LyricSourceKind>(stored, out var parsed))
        {
            return parsed;
        }

        return LyricSourceKind.Auto;
    }

    public void Set(SingleSongBase item, LyricSourceKind kind)
    {
        var key = Key(item);
        if (_values is not null)
        {
            if (kind == LyricSourceKind.Auto) _values.Remove(key);
            else _values[key] = kind.ToString();
            return;
        }

        var container = AppData.Current.LocalSettings.GetOrCreateContainer(ContainerName);
        if (kind == LyricSourceKind.Auto) container.Remove(key);
        else container.Set(key, kind.ToString());
    }

    private static string Key(SingleSongBase item)
    {
        return $"{item.ProviderId}:{item.ActualId}";
    }
}
