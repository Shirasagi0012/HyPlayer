using System;
using System.Threading.Tasks;

namespace HyPlayer.Services.Abstractions;

public sealed record StoreUpdateInfo(
    bool IsMandatory,
    Version? Version,
    string? UpdateLog,
    string DownloadLink);

public interface IStoreUpdateService
{
    bool IsSupported { get; }

    Task<StoreUpdateInfo> GetUpdateAsync();
}
