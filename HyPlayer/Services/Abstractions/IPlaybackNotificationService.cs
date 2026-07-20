using System;
using System.Threading.Tasks;
using HyPlayer.Classes;

namespace HyPlayer.Services.Abstractions;

/// <summary>
/// 播放通知服务，负责 SMTC（系统媒体控制）和封面加载。
/// </summary>
public interface IPlaybackNotificationService
{
    /// <summary>
    /// 曲目切换时调用（更新 SMTC、封面等）
    /// </summary>
    Task OnTrackChangedAsync(HyPlayItem item);

    /// <summary>
    /// 刷新封面
    /// </summary>
    Task RefreshCoverAsync(HyPlayItem item);

}
