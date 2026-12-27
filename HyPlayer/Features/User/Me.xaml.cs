using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Features.User;

public sealed partial class Me : UserControl
{
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    public Me()
    {
        ViewModel = Ioc.Default.GetRequiredService<MeViewModel>();
        InitializeComponent();
        DataContext = this;
        SizeChanged += OnMeSizeChanged;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public MeViewModel ViewModel { get; }

    private void OnMeSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 900;
        Grid.SetColumn(SecondGrid, narrow ? 0 : 1);
        Grid.SetRow(SecondGrid, narrow ? 1 : 0);
        Grid.SetColumnSpan(FirstGrid, narrow ? 2 : 1);
        Grid.SetColumnSpan(SecondGrid, narrow ? 2 : 1);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _ = ViewModel.Start(e.Parameter as string);
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ViewModel.Cancel();
    }

    private void SonglistItem_Tapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.Tag is not AppRoute target) return;
        _taskRunner.Forget(_navigator.NavigateAsync(target), "navigate to user songlist route");
    }

    private void PlayBtn_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as Control)?.Tag is not MusicResource resource) return;
        _taskRunner.Forget(_navigator.PlayAsync(resource), "play user songlist");
    }
}
