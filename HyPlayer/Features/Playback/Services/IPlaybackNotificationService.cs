using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

/// <summary>
///     播放通知服务，负责系统媒体控制和封面加载
/// </summary>
public interface IPlaybackNotificationService
{
    /// <summary>
    ///     曲目切换时调用（更新系统媒体信息和封面）
    /// </summary>
    Task OnTrackChangedAsync(SingleSongBase providerItem);

    /// <summary>
    ///     刷新封面
    /// </summary>
    Task RefreshCoverAsync(SingleSongBase providerItem, bool forceRefresh = false);

    void PreloadCover(SingleSongBase providerItem);
}
