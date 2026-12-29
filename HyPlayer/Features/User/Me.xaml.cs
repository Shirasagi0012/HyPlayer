using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Features.User;

public sealed partial class Me : UserControl
{
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly UISettings _uiSettings = Ioc.Default.GetRequiredService<UISettings>();

    public Me()
    {
        ViewModel = Ioc.Default.GetRequiredService<MeViewModel>();
        InitializeComponent();
        DataContext = this;
        UpdateHeaderAcrylicTheme();
        ActualThemeVariantChanged += (_, _) => UpdateHeaderAcrylicTheme();
        SizeChanged += OnMeSizeChanged;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public MeViewModel ViewModel { get; }
    public bool ShowHeaderBlur => _uiSettings.ListHeaderAcrylicBlur;
    public double HeaderOverlayOpacity => ShowHeaderBlur ? 0.35 : 1.0;

    private void UpdateHeaderAcrylicTheme()
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        HeaderAcrylic.TintColor = isLight ? Colors.White : Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C);
        HeaderAcrylic.FallbackColor = HeaderAcrylic.TintColor;
    }

    private void OnMeSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 900;
        Grid.SetColumn(SecondGrid, narrow ? 0 : 1);
        Grid.SetRow(SecondGrid, narrow ? 1 : 0);
        Grid.SetColumnSpan(FirstGrid, narrow ? 2 : 1);
        Grid.SetColumnSpan(SecondGrid, narrow ? 2 : 1);
        UserAvatar.Width = UserAvatar.Height = narrow ? 88 : 112;
        TextBoxSignature.IsVisible = e.NewSize.Width >= 640;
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
