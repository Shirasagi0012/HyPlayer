using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Controls;
using HyPlayer.Services.Abstractions;
using HyPlayer.ViewModels;

namespace HyPlayer.Pages;

/// <summary>
/// Displays album information and its songs grouped by disc.
/// </summary>
public sealed partial class AlbumPage : UserControl
{
    private readonly INavigationService _navigation =
        Ioc.Default.GetRequiredService<INavigationService>();

    public AlbumPageViewModel ViewModel { get; }

    public AlbumPage()
    {
        ViewModel = Ioc.Default.GetRequiredService<AlbumPageViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        var albumId = e.Parameter switch
        {
            NCAlbum album => album.Id,
            string id => id,
            _ => string.Empty
        };

        ViewModel.LoadAlbumInfo(albumId).SafeFireAndForget();
        ViewModel.LoadAlbumDynamic(albumId).SafeFireAndForget();
    }

    private async void TextBoxAuthor_OnTapped(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Artists.Count > 1)
            await new ArtistSelectDialog(ViewModel.Artists).ShowAsync();
        else if (ViewModel.Artists.Count == 1)
            _navigation.Navigate(typeof(ArtistPage), ViewModel.Artists[0].Id);
    }

    private void AlbumPage_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RectangleImage.IsVisible = e.NewSize.Width >= 1024;
    }
}
