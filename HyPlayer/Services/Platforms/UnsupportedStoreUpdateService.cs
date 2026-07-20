using System;
using System.Threading.Tasks;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services.Platforms;

public sealed class UnsupportedStoreUpdateService : IStoreUpdateService
{
    public bool IsSupported => false;

    public Task<StoreUpdateInfo> GetUpdateAsync() =>
        Task.FromException<StoreUpdateInfo>(
            new PlatformNotSupportedException("Microsoft Store updates are only available on Windows."));
}
