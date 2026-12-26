using System.Collections.Generic;
using HyPlayer.Platform.AppData;

namespace HyPlayer.Features.Account.Services;

public interface IAuthSessionStore
{
    IReadOnlyDictionary<string, string> Load();
    void Save(IReadOnlyDictionary<string, string> sessionValues);
}

public sealed class AuthSessionStore : IAuthSessionStore
{
    private const string ContainerName = "AuthSession";

    public IReadOnlyDictionary<string, string> Load()
    {
        if (!AppData.Current.LocalSettings.TryGetContainer(ContainerName, out var container))
            return new Dictionary<string, string>();

        var values = new Dictionary<string, string>();
        foreach (var key in container.Keys)
        {
            if (container.TryGet<string>(key, out var value))
                values[key] = value;
        }

        return values;
    }

    public void Save(IReadOnlyDictionary<string, string> sessionValues)
    {
        var container = AppData.Current.LocalSettings.GetOrCreateContainer(ContainerName);
        container.Clear();
        foreach (var item in sessionValues)
            container.Set(item.Key, item.Value);
    }
}
