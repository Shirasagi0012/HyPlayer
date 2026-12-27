#nullable enable
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyPlayer.Application.Threading;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Shell.ExpandedPlayer;

public partial class ExpandedPlayerViewModel : ObservableObject, IDisposable
{
    private readonly IAuthService _authService;
    private readonly IUIThreadDispatcher _uiThreadDispatcher;
    private bool _disposedValue;

    public ExpandedPlayerViewModel(
        PlayCoreBase playCore,
        IPlaybackControlService control,
        PlaybackStateService state,
        ILyricService lyricService,
        IUIThreadDispatcher uiThreadDispatcher,
        PlaybackSettings playbackSettings,
        UISettings uiSettings,
        LyricSettings lyricSettings,
        IAuthService authService)
    {
        PlayCore = playCore;
        Control = control;
        State = state;
        LyricService = lyricService;
        _uiThreadDispatcher = uiThreadDispatcher;
        PlaybackSettings = playbackSettings;
        UISettings = uiSettings;
        LyricSettings = lyricSettings;
        _authService = authService;

        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://HyPlayer/Assets/icon.png"));
            Cover = new Bitmap(stream);
        }
        catch
        {
        }

        SyncFromState();
        State.PropertyChanged += OnPlaybackStatePropertyChanged;
        _authService.SongLikeStatusChanged += OnSongLikeStatusChanged;
    }

    [ObservableProperty] public partial SingleSongBase? NowPlayingProviderItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    public partial PlaybackCurrentItemSnapshot? NowPlayingSnapshot { get; set; }

    [ObservableProperty] public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    public partial TimeSpan Position { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    public partial TimeSpan Duration { get; set; }

    internal double DurationMilliseconds => Duration != TimeSpan.Zero
        ? Duration.TotalMilliseconds : NowPlayingSnapshot?.Duration ?? 0;

    public double Progress => DurationMilliseconds > 0 ? Position.TotalMilliseconds / DurationMilliseconds : 0;

    internal void SeekToFraction(double value)
    {
        var duration = DurationMilliseconds;
        if (duration > 0) SeekCommand.Execute(TimeSpan.FromMilliseconds(value * duration));
    }

    [ObservableProperty] public partial double Volume { get; set; }
    [ObservableProperty] public partial string ActiveStrategyId { get; set; } = "seq";
    [ObservableProperty] public partial HyLyricInfo LyricInfo { get; set; } = new();
    [ObservableProperty] public partial int LyricIndex { get; set; }
    [ObservableProperty] public partial bool IsInFm { get; set; }
    [ObservableProperty] public partial string QualityTag { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsLoadingTrack { get; set; }
    [ObservableProperty] public partial string SongName { get; set; } = string.Empty;
    [ObservableProperty] public partial string Album { get; set; } = string.Empty;
    [ObservableProperty] public partial string Artist { get; set; } = string.Empty;
    [ObservableProperty] public partial Bitmap? Cover { get; set; }
    [ObservableProperty] public partial bool IsLiked { get; set; }
    [ObservableProperty] public partial bool IsPlaylistVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackAccentBrush))]
    public partial PlaybackThemeSnapshot DisplayedTheme { get; set; } = PlaybackThemeSnapshot.Default;

    public SolidColorBrush PlaybackAccentBrush => DisplayedTheme.AccentBrush;

    public PlayCoreBase PlayCore { get; }
    public IPlaybackControlService Control { get; }
    public PlaybackStateService State { get; }
    public ILyricService LyricService { get; }
    public PlaybackSettings PlaybackSettings { get; }
    public UISettings UISettings { get; }
    public LyricSettings LyricSettings { get; }

    [RelayCommand]
    private void TogglePlayPause() => Control.TogglePlayPause();

    [RelayCommand]
    private async Task MoveNextAsync() => await Control.MoveNextAndPlayAsync(true);

    [RelayCommand]
    private async Task MovePreviousAsync() => await Control.MovePreviousAndPlayAsync();

    [RelayCommand]
    private async Task ChangePlayMode()
    {
        var next = ActiveStrategyId switch
        {
            "seq" => "sgl",
            "sgl" => "shn",
            _ => "seq"
        };
        await Control.SetPlayModeAsync(next);
        PlaybackSettings.ActiveStrategyId = next;
        ActiveStrategyId = next;
    }

    [RelayCommand]
    private async Task SeekAsync(TimeSpan position) => await Control.SeekAsync(position);

    [RelayCommand]
    private void LikeSong()
    {
        IsLiked = !IsLiked;
        _authService.LikeSong();
    }

    [RelayCommand]
    private void TogglePlaylist() => IsPlaylistVisible = !IsPlaylistVisible;

    private void OnSongLikeStatusChanged(object? sender, SongLikeStatusChangedEventArgs args)
    {
        RunOnUIThread(() => IsLiked = args.IsLiked);
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        RunOnUIThread(() =>
        {
            switch (args.PropertyName)
            {
                case nameof(PlaybackStateService.NowPlayingProviderItem):
                case nameof(PlaybackStateService.NowPlayingSnapshot):
                    SyncFromState();
                    break;
                case nameof(PlaybackStateService.IsPlaying):
                    IsPlaying = State.IsPlaying;
                    break;
                case nameof(PlaybackStateService.LyricInfo):
                    LyricInfo = State.LyricInfo;
                    break;
                case nameof(PlaybackStateService.Position):
                    Position = State.Position;
                    break;
                case nameof(PlaybackStateService.Duration):
                    Position = State.Position;
                    Duration = State.Duration;
                    break;
                case nameof(PlaybackStateService.Volume):
                    Volume = State.Volume;
                    break;
                case nameof(PlaybackStateService.ActiveStrategyId):
                    ActiveStrategyId = State.ActiveStrategyId;
                    break;
                case nameof(PlaybackStateService.IsInFm):
                    IsInFm = State.IsInFm;
                    break;
                case nameof(PlaybackStateService.QualityTag):
                    QualityTag = State.QualityTag;
                    break;
                case nameof(PlaybackStateService.IsLoadingTrack):
                    IsLoadingTrack = State.IsLoadingTrack;
                    break;
                case nameof(PlaybackStateService.LyricIndex):
                    LyricIndex = State.LyricIndex;
                    break;
            }
        });
    }

    public void SyncFromState()
    {
        NowPlayingProviderItem = State.NowPlayingProviderItem ?? PlayCore.CurrentSong;
        NowPlayingSnapshot =
            State.NowPlayingSnapshot ?? PlaybackCurrentItemSnapshot.FromProvider(NowPlayingProviderItem);
        IsPlaying = State.IsPlaying;
        Volume = State.Volume;
        Position = State.Position;
        Duration = State.Duration;
        ActiveStrategyId = State.ActiveStrategyId;
        LyricInfo = State.LyricInfo;
        LyricIndex = State.LyricIndex;
        IsInFm = State.IsInFm;
        QualityTag = State.QualityTag;
        IsLoadingTrack = State.IsLoadingTrack;
        if (NowPlayingSnapshot != null)
        {
            SongName = NowPlayingSnapshot.Name;
            Album = NowPlayingSnapshot.AlbumName;
            Artist = NowPlayingSnapshot.ArtistText;
        }
        else
        {
            SongName = string.Empty;
            Album = string.Empty;
            Artist = string.Empty;
        }
    }

    private void RunOnUIThread(Action action) => _ = _uiThreadDispatcher.TryRunAsync(action);

    public void Dispose()
    {
        if (_disposedValue) return;
        _disposedValue = true;
        State.PropertyChanged -= OnPlaybackStatePropertyChanged;
        _authService.SongLikeStatusChanged -= OnSongLikeStatusChanged;
    }
}
