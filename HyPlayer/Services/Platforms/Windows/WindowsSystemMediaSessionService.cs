using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using HyPlayer.Services.Abstractions;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Storage.Streams;
using WinRT;

namespace HyPlayer.Services.Platforms.Windows;

/// <summary>
/// Hosts Windows SMTC for the unpackaged Avalonia desktop window.
/// </summary>
public sealed class WindowsSystemMediaSessionService : ISystemMediaSessionService
{
    private const string RuntimeClassName = "Windows.Media.SystemMediaTransportControls";

    private static readonly Guid InteropInterfaceId =
        new("DDB0472D-C911-4A1F-86D9-DC3D71A95F5A");

    private static readonly Guid SystemMediaTransportControlsInterfaceId =
        new("99FA3FF4-1742-42A6-902E-087D41F965EC");

    private SystemMediaTransportControls? systemMediaControls;
    private InMemoryRandomAccessStream? thumbnailStream;
    private bool disposed;

    public bool IsSupported => systemMediaControls is not null;

    public event Action<SystemMediaCommand>? CommandRequested;

    public event Action<TimeSpan>? PlaybackPositionChangeRequested;

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (systemMediaControls is not null)
            return;

        try
        {
            var controls = GetForMainWindow();
            controls.IsPlayEnabled = true;
            controls.IsPauseEnabled = true;
            controls.IsNextEnabled = true;
            controls.IsPreviousEnabled = true;
            controls.IsEnabled = true;
            controls.DisplayUpdater.Type = MediaPlaybackType.Music;
            controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            controls.ButtonPressed += OnButtonPressed;
            controls.PlaybackPositionChangeRequested += OnPlaybackPositionChangeRequested;
            systemMediaControls = controls;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Windows system media controls are unavailable: {ex.Message}");
        }
    }

    public void UpdatePlaybackState(SystemMediaPlaybackState state)
    {
        if (systemMediaControls is not { } controls)
            return;

        controls.PlaybackStatus = state switch
        {
            SystemMediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
            SystemMediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
            _ => MediaPlaybackStatus.Closed
        };
    }

    public void UpdateTimeline(TimeSpan position, TimeSpan duration)
    {
        if (systemMediaControls is not { } controls)
            return;

        controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            Position = position,
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = duration,
            MaxSeekTime = duration
        });
    }

    public void UpdateMetadata(string title, string artist, string albumTitle)
    {
        if (systemMediaControls is not { } controls)
            return;

        var updater = controls.DisplayUpdater;
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = title ?? string.Empty;
        updater.MusicProperties.Artist = artist ?? string.Empty;
        updater.MusicProperties.AlbumTitle = albumTitle ?? string.Empty;
        updater.Update();
    }

    public async Task UpdateThumbnailAsync(byte[] imageBytes)
    {
        if (systemMediaControls is not { } controls || imageBytes.Length == 0)
            return;

        var newStream = new InMemoryRandomAccessStream();
        await newStream.WriteAsync(imageBytes.AsBuffer());
        newStream.Seek(0);

        var updater = controls.DisplayUpdater;
        updater.Type = MediaPlaybackType.Music;
        updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(newStream);
        updater.Update();

        var oldStream = thumbnailStream;
        thumbnailStream = newStream;
        oldStream?.Dispose();
    }

    private void OnButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var command = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => SystemMediaCommand.Play,
            SystemMediaTransportControlsButton.Pause => SystemMediaCommand.Pause,
            SystemMediaTransportControlsButton.Next => SystemMediaCommand.Next,
            SystemMediaTransportControlsButton.Previous => SystemMediaCommand.Previous,
            _ => (SystemMediaCommand?)null
        };
        if (command is { } value)
            CommandRequested?.Invoke(value);
    }

    private void OnPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args) =>
        PlaybackPositionChangeRequested?.Invoke(args.RequestedPlaybackPosition);

    private static unsafe SystemMediaTransportControls GetForMainWindow()
    {
        var handle = GetMainWindowHandle();
        using var interop = ActivationFactory.Get(RuntimeClassName, InteropInterfaceId);
        var result = IntPtr.Zero;
        var interfaceId = SystemMediaTransportControlsInterfaceId;
        var vtable = *(IntPtr**)interop.ThisPtr;
        var getForWindow =
            (delegate* unmanaged[Stdcall, MemberFunction]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[6];

        var hresult = getForWindow(interop.ThisPtr, handle, &interfaceId, &result);
        ExceptionHelpers.ThrowExceptionForHR(hresult);

        try
        {
            return MarshalInspectable<SystemMediaTransportControls>.FromAbi(result);
        }
        finally
        {
            MarshalInspectable<SystemMediaTransportControls>.DisposeAbi(result);
        }
    }

    private static IntPtr GetMainWindowHandle()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow?.TryGetPlatformHandle() is not { Handle: not 0 } platformHandle)
        {
            throw new InvalidOperationException("The main window is not ready for media controls.");
        }

        return platformHandle.Handle;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        if (systemMediaControls is { } controls)
        {
            controls.ButtonPressed -= OnButtonPressed;
            controls.PlaybackPositionChangeRequested -= OnPlaybackPositionChangeRequested;
            controls.IsEnabled = false;
        }

        thumbnailStream?.Dispose();
        thumbnailStream = null;
        systemMediaControls = null;
    }
}
