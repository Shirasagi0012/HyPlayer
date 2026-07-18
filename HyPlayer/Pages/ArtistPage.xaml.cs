using AsyncAwaitBestPractices;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.ViewModels;

namespace HyPlayer.Pages;

/// <summary>
/// Displays artist information, songs, and albums.
/// </summary>
public sealed partial class ArtistPage : UserControl
{
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();

    public ArtistPageViewModel ViewModel => (ArtistPageViewModel)DataContext!;
    public bool ListHeaderAcrylicBlur =>
        Ioc.Default.GetRequiredService<Setting>().listHeaderAcrylicBlur;

    public ArtistPage()
    {
        DataContext = Ioc.Default.GetRequiredService<ArtistPageViewModel>();
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is not string artistId)
        {
            _notification.ShowMessage("艺人ID为空", "请检查传入的参数是否正确");
            return;
        }

        ViewModel.InitializeArtistInfo(artistId).SafeFireAndForget();
    }

    private void Pivot_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ViewModel.CurrentPage = 0;
    }

    private void ArtistPage_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RectangleImage.IsVisible = e.NewSize.Width >= 1024;
    }
}
