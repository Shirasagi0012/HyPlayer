using System;
using System.Threading.Tasks;
using HyPlayer.Services.Abstractions;
using Windows.Services.Store;

namespace HyPlayer.Services.Platforms.Windows;

public sealed class WindowsStoreUpdateService : IStoreUpdateService
{
    public bool IsSupported => true;

    public async Task<StoreUpdateInfo> GetUpdateAsync()
    {
        var storeContext = StoreContext.GetDefault();
        var packageUpdates = await storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
        var update = packageUpdates.Count > 0 ? packageUpdates[0] : null;
        return new StoreUpdateInfo(
            update?.Mandatory ?? false,
            update is null
                ? null
                : new Version(
                    update.Package.Id.Version.Major,
                    update.Package.Id.Version.Minor,
                    update.Package.Id.Version.Build,
                    update.Package.Id.Version.Revision),
            update?.Package.Description,
            "ms-windows-store://pdp/?productid=9N5TD916686K");
    }
}
