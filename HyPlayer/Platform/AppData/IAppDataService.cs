using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace HyPlayer.Platform.AppData;

public enum AppDataArea
{
    Local,
    Cache,
    Temporary
}

public interface IAppDataService
{
    Guid InstallationId { get; }

    ISettingsStore LocalSettings { get; }

    IReadOnlyList<string> StartupDiagnostics { get; }

    string GetRootPath(AppDataArea area);

    string GetPath(AppDataArea area, params string[] segments);

    string GetDefaultMusicDirectory();
}

public interface ISettingsStore
{
    IReadOnlyCollection<string> Keys { get; }

    T Get<T>(string key, T defaultValue);

    bool TryGet<T>(string key, [MaybeNullWhen(false)] out T value);

    void Set<T>(string key, T value);

    bool Remove(string key);

    void Clear();

    ISettingsStore GetOrCreateContainer(string name);

    bool TryGetContainer(string name, [NotNullWhen(true)] out ISettingsStore? container);

    bool DeleteContainer(string name);
}
