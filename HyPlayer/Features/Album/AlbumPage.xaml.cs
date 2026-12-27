using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Features.Artist;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.UI.Dialogs;

namespace HyPlayer.Features.Album;

public sealed partial class AlbumPage : UserControl
{
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();

    public AlbumPage()
    {
        ViewModel = Ioc.Default.GetRequiredService<AlbumPageViewModel>();
        InitializeComponent();
        DataContext = this;
        SizeChanged += OnAlbumPageSizeChanged;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public AlbumPageViewModel ViewModel { get; }

    private void OnAlbumPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RectangleImage.IsVisible = e.NewSize.Width >= 760;
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        var albumId = e.Parameter switch
        {
            AlbumBase album => album.ActualId,
            string id => id,
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(albumId)) return;
        ViewModel.LoadAlbumInfo(albumId).SafeFireAndForget();
        ViewModel.LoadAlbumDynamic(albumId).SafeFireAndForget();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        SongContainer.ReleaseResources();
    }

    private async void TextBoxAuthor_OnTapped(object? sender, RoutedEventArgs routedEventArgs)
    {
        if (ViewModel.Artists is not { Count: > 0 })
            return;

        if (ViewModel.Artists.Count > 1)
            await new ArtistSelectDialog(ViewModel.Artists).ShowAsync();
        else
            _navigation.Navigate(typeof(ArtistPage), ViewModel.Artists[0].ActualId);
    }

    private async void PlayAll_Click(object? sender, RoutedEventArgs e)
    {
        await SongContainer.PlayAllAsync();
    }

    private async void AddAll_Click(object? sender, RoutedEventArgs e)
    {
        await SongContainer.AddAllToPlaylistAsync();
    }

    private void DownloadAll_Click(object? sender, RoutedEventArgs e)
    {
        SongContainer.DownloadAllLoaded();
    }
}
