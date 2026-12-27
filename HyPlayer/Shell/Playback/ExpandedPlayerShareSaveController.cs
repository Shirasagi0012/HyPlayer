#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using HyPlayer.Application.Notifications;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.UI.Dialogs;

namespace HyPlayer.Shell.Playback;

public sealed class ExpandedPlayerShareSaveController
{
    private readonly Func<string> _getSongTitle;
    private readonly INotificationService _notification;
    private readonly PlayCoreBase _playCore;
    private readonly PlaybackStateService _state;

    public ExpandedPlayerShareSaveController(
        PlaybackStateService state,
        HttpClient httpClient,
        PlayCoreBase playCore,
        INotificationService notification,
        Func<string> getSongTitle)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _playCore = playCore ?? throw new ArgumentNullException(nameof(playCore));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _getSongTitle = getSongTitle ?? throw new ArgumentNullException(nameof(getSongTitle));
    }

    public void CopySongName()
    {
        _ = AvaloniaPlatformBridge.TryCopyTextAsync(_getSongTitle());
    }

    public async Task SaveAlbumImageAsync()
    {
        try
        {
            var bytes = _state.CoverBytes;
            if (bytes is null || bytes.Length == 0) return;

            var topLevel = AvaloniaPlatformBridge.TryGetMainTopLevel();
            if (topLevel?.StorageProvider is null) return;

            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = (_playCore.CurrentSong?.Name ?? _state.NowPlayingSnapshot?.Name ?? "Cover") + "-Cover.jpg",
                FileTypeChoices = [new FilePickerFileType("图片文件") { Patterns = ["*.jpg", "*.png"] }]
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            _notification.ShowMessage("专辑封面已保存");
        }
        catch (Exception ex)
        {
            _notification.ShowException("专辑封面保存失败", ex);
        }
    }

    public void ShowLyricShareDialog()
    {
        _ = new LyricShareDialog
        {
            Lyrics = _state.LyricInfo.Lyrics
        }.ShowAsync();
    }
}
