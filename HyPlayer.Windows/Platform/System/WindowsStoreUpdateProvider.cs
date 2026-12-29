#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.SystemServices;
using Windows.Services.Store;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Queries Microsoft Store package updates via <see cref="StoreContext" /> when packaged as MSIX.
/// </summary>
public sealed class WindowsStoreUpdateProvider : IStoreUpdateProvider
{
    public bool IsSupported => true;

    public async Task<(bool IsMandatory, Version? Version, string? UpdateLog, DateTime? UpdateTime, string DownloadLink)> CheckForUpdateAsync(
        CancellationToken ct = default)
    {
        var storeContext = StoreContext.GetDefault();
        var packageUpdates = await storeContext.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(ct).ConfigureAwait(false);
        var update = packageUpdates.Count > 0 ? packageUpdates[0] : null;
        var version = update is null
            ? null
            : new Version(
                update.Package.Id.Version.Major,
                update.Package.Id.Version.Minor,
                update.Package.Id.Version.Build,
                update.Package.Id.Version.Revision);

        return (
            update?.Mandatory ?? false,
            version,
            update?.Package.Description,
            null,
            "ms-windows-store://pdp/?productid=9N5TD916686K");
    }
}
