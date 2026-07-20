using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services;

/// <summary>
/// 通知服务实现，管理 UI 消息提示与线程调度
/// </summary>
public class NotificationService : INotificationService
{
    private readonly IUIStateService _uiState;

    public NotificationService(IUIStateService uiState)
    {
        _uiState = uiState;
    }

    /// <inheritdoc />
    public void ShowMessage(string title, string? message = null)
    {
        _uiState.TeachingTipList.Enqueue(new KeyValuePair<string, string?>(title, message));
        _ = InvokeOnUIThread(() =>
        {
            var tip = _uiState.GlobalTip as FATeachingTip;
            if (tip != null && !tip.IsOpen)
                _uiState.RollTeachingTip(false);
        });
    }

    /// <inheritdoc />
    public Task InvokeOnUIThread(Action action)
    {
        if (_uiState.IsInBackground) return Task.CompletedTask;
        return Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Normal).GetTask();
    }
}
