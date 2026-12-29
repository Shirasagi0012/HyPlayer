using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;

namespace HyPlayer.Features.Artist;

public sealed partial class ArtistPage : UserControl
{
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly UISettings _uiSettings = Ioc.Default.GetRequiredService<UISettings>();

    public ArtistPage()
    {
        ViewModel = Ioc.Default.GetRequiredService<ArtistPageViewModel>();
        InitializeComponent();
        DataContext = this;
        UpdateHeaderAcrylicTheme();
        ActualThemeVariantChanged += (_, _) => UpdateHeaderAcrylicTheme();
        SizeChanged += OnArtistPageSizeChanged;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public ArtistPageViewModel ViewModel { get; }
    public bool ShowHeaderBlur => _uiSettings.ListHeaderAcrylicBlur;
    public double HeaderOverlayOpacity => ShowHeaderBlur ? 0.35 : 1.0;

    private void UpdateHeaderAcrylicTheme()
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        HeaderAcrylic.TintColor = isLight ? Colors.White : Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C);
        HeaderAcrylic.FallbackColor = HeaderAcrylic.TintColor;
    }

    private void OnArtistPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RectangleImage.IsVisible = e.NewSize.Width >= 720;
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is not string artistId || string.IsNullOrWhiteSpace(artistId))
        {
            _notification.ShowMessage("艺人ID为空", "请检查传入的参数是否正确");
            return;
        }

        ViewModel.InitializeArtistInfo(artistId).SafeFireAndForget();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ViewModel.Cancel();
        HotSongContainer.ReleaseResources();
        AllSongContainer.ReleaseResources();
        AlbumContainer.ReleaseResources();
    }
}
