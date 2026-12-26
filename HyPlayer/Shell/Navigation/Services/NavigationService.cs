using System;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Media.Animation;

namespace HyPlayer.Shell.Navigation.Services;

/// <summary>
/// 纯导航服务实现，使用 FAFrame 原生导航栈。
/// </summary>
public class NavigationService : INavigationService
{
    private Type? _lastPageType;
    private object? _lastParameter;

    /// <inheritdoc />
    public FAFrame? RootFrame { get; set; }

    /// <inheritdoc />
    public bool CanGoBack => RootFrame?.CanGoBack ?? false;

    /// <inheritdoc />
    public void Navigate(Type pageType, object? parameter = null,
        FANavigationTransitionInfo? transition = null)
    {
        if (RootFrame?.CurrentSourcePageType == pageType &&
            _lastPageType == pageType &&
            Equals(_lastParameter, parameter))
            return;

        if (RootFrame?.Navigate(pageType, parameter, transition
            ?? new FASlideNavigationTransitionInfo
                { Effect = FASlideNavigationTransitionEffect.FromRight }) == true)
        {
            _lastPageType = pageType;
            _lastParameter = parameter;
        }
    }

    /// <inheritdoc />
    public void NavigateBack()
    {
        if (RootFrame?.CanGoBack == true)
        {
            RootFrame.GoBack();
            _lastPageType = RootFrame.CurrentSourcePageType;
            _lastParameter = null;
        }
    }

    /// <inheritdoc />
    public void NavigateRefresh()
    {
        if (RootFrame?.Content is null || RootFrame.CurrentSourcePageType is null) return;
        RootFrame.Navigate(RootFrame.CurrentSourcePageType, _lastParameter);
        _lastPageType = RootFrame.CurrentSourcePageType;
    }

    /// <inheritdoc />
    public void ClearContent()
    {
        if (RootFrame is not null)
        {
            RootFrame.Content = null;
            _lastPageType = null;
            _lastParameter = null;
        }
    }
}
