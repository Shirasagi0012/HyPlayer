using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Netease.Legacy;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Shell.Playback;
using HyPlayer.Shell.Services;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;

namespace HyPlayer.Shell.Input;

public sealed class KeyboardShortcutService : IKeyboardShortcutService
{
    private static readonly TimeSpan SeekStep = TimeSpan.FromSeconds(5);
    private const int VolumeStep = 5;

    private readonly IAuthService _auth;
    private readonly IBackgroundTaskRunner _backgroundTasks;
    private readonly IPlaybackControlService _playback;
    private readonly PlaybackStateService _playbackState;
    private readonly IPlayer _player;
    private readonly UISettings _settings;
    private readonly IShellHostStateService _shellHost;
    private readonly IPlaybackSurfaceCoordinator _surface;

    private Window? _attachedWindow;
    private KeyboardShortcutEntry? _capturing;

    public KeyboardShortcutService(
        IPlaybackControlService playback,
        PlaybackStateService playbackState,
        IPlayer player,
        IAuthService auth,
        IPlaybackSurfaceCoordinator surface,
        IShellHostStateService shellHost,
        IBackgroundTaskRunner backgroundTasks,
        UISettings settings)
    {
        _playback = playback;
        _playbackState = playbackState;
        _player = player;
        _auth = auth;
        _surface = surface;
        _shellHost = shellHost;
        _backgroundTasks = backgroundTasks;
        _settings = settings;

        Entries = CreateEntries();
    }

    public ObservableCollection<KeyboardShortcutEntry> Entries { get; }

    public event EventHandler? MuteChanged;

    public void Attach(Window window)
    {
        if (ReferenceEquals(_attachedWindow, window)) return;
        if (_attachedWindow is not null) Detach(_attachedWindow);

        _attachedWindow = window;
        window.AddHandler(InputElement.KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
    }

    public void Detach(Window window)
    {
        if (!ReferenceEquals(_attachedWindow, window)) return;

        window.RemoveHandler(InputElement.KeyDownEvent, Window_KeyDown);
        _attachedWindow = null;
        CancelCapture();
    }

    public void BeginCapture(KeyboardShortcutEntry entry)
    {
        if (_capturing is not null) _capturing.IsCapturing = false;
        _capturing = entry;
        entry.IsCapturing = true;
    }

    public void CancelCapture()
    {
        if (_capturing is not null) _capturing.IsCapturing = false;
        _capturing = null;
    }

    public void Clear(KeyboardShortcutEntry entry)
    {
        entry.IsCapturing = false;
        if (ReferenceEquals(_capturing, entry)) _capturing = null;
        entry.Binding = string.Empty;
        Save();
    }

    public void ResetAll()
    {
        CancelCapture();
        foreach (var entry in Entries) entry.Binding = entry.DefaultBinding;
        Save();
    }

    private ObservableCollection<KeyboardShortcutEntry> CreateEntries()
    {
        var entries = new ObservableCollection<KeyboardShortcutEntry>
        {
            new() { Id = "playpause", Name = "播放 / 暂停", DefaultBinding = "Space", Action = KeyboardShortcutAction.TogglePlayPause },
            new() { Id = "previous", Name = "上一首", DefaultBinding = "Ctrl+Left", Action = KeyboardShortcutAction.PreviousTrack },
            new() { Id = "next", Name = "下一首", DefaultBinding = "Ctrl+Right", Action = KeyboardShortcutAction.NextTrack },
            new() { Id = "seekback", Name = "后退 5 秒", DefaultBinding = "Ctrl+Shift+Left", Action = KeyboardShortcutAction.SeekBackward, Repeatable = true },
            new() { Id = "seekforward", Name = "快进 5 秒", DefaultBinding = "Ctrl+Shift+Right", Action = KeyboardShortcutAction.SeekForward, Repeatable = true },
            new() { Id = "volumeup", Name = "音量 +5", DefaultBinding = "Ctrl+Up", Action = KeyboardShortcutAction.VolumeUp, Repeatable = true },
            new() { Id = "volumedown", Name = "音量 -5", DefaultBinding = "Ctrl+Down", Action = KeyboardShortcutAction.VolumeDown, Repeatable = true },
            new() { Id = "mute", Name = "静音", DefaultBinding = "Ctrl+M", Action = KeyboardShortcutAction.ToggleMute },
            new() { Id = "like", Name = "喜欢当前歌曲", DefaultBinding = "Ctrl+L", Action = KeyboardShortcutAction.ToggleLike },
            new() { Id = "lyrics", Name = "打开 / 收起歌词页", DefaultBinding = "Ctrl+E", Action = KeyboardShortcutAction.ToggleExpandedPlayer },
            new() { Id = "search", Name = "搜索", DefaultBinding = "Ctrl+F", Action = KeyboardShortcutAction.FocusSearch },
            new() { Id = "fullscreen", Name = "全屏", DefaultBinding = "F11", Action = KeyboardShortcutAction.ToggleFullScreen }
        };
        var saved = Parse(_settings.KeyboardShortcutBindings);
        foreach (var entry in entries)
            entry.Binding = saved.TryGetValue(entry.Id, out var binding) ? binding : entry.DefaultBinding;
        return entries;
    }

    private static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>();
        foreach (var pair in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index > 0) result[pair[..index]] = pair[(index + 1)..];
        }
        return result;
    }

    private void Save()
    {
        var builder = new StringBuilder();
        foreach (var entry in Entries) builder.Append(entry.Id).Append('=').Append(entry.Binding).Append(';');
        _settings.KeyboardShortcutBindings = builder.ToString();
    }

    private void Assign(KeyboardShortcutEntry entry, string binding)
    {
        foreach (var other in Entries)
            if (!ReferenceEquals(other, entry) &&
                string.Equals(other.Binding, binding, StringComparison.OrdinalIgnoreCase))
                other.Binding = string.Empty;
        entry.Binding = binding;
        entry.IsCapturing = false;
        _capturing = null;
        Save();
    }

    private static bool IsModifier(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private static string Format(Key key, bool ctrl, bool shift, bool alt)
    {
        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (shift) parts.Add("Shift");
        if (alt) parts.Add("Alt");
        parts.Add(key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
            _ => key.ToString()
        });
        return string.Join('+', parts);
    }

    private bool IsTextInputFocused()
    {
        var focused = _attachedWindow?.FocusManager?.GetFocusedElement();
        return focused is TextBox or AutoCompleteBox;
    }

    private static bool IsEditingKey(Key key, bool ctrl, bool alt)
    {
        if (alt) return false;
        if (key is Key.Left or Key.Right or Key.Up or Key.Down
            or Key.Home or Key.End or Key.Back or Key.Delete or Key.Space)
            return true;
        if (ctrl)
            return key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y;
        return key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9);
    }

    private void Window_KeyDown(object? sender, KeyEventArgs args)
    {
        var key = args.Key;
        if (IsModifier(key)) return;
        var ctrl = args.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = args.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = args.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (_capturing is { } capturing)
        {
            args.Handled = true;
            if (key == Key.Escape && !ctrl && !shift && !alt)
            {
                CancelCapture();
                return;
            }

            Assign(capturing, Format(key, ctrl, shift, alt));
            return;
        }

        if (!_settings.KeyboardShortcutsEnabled) return;
        var binding = Format(key, ctrl, shift, alt);
        var entry = Entries.FirstOrDefault(e =>
            string.Equals(e.Binding, binding, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return;
        if (IsTextInputFocused() && IsEditingKey(key, ctrl, alt)) return;

        args.Handled = Execute(entry.Action);
    }

    private bool Execute(KeyboardShortcutAction action)
    {
        switch (action)
        {
            case KeyboardShortcutAction.TogglePlayPause:
                if (_playbackState.NowPlayingProviderItem is null) return false;
                _playback.TogglePlayPause();
                return true;
            case KeyboardShortcutAction.PreviousTrack:
                if (_playbackState.IsInFm)
                    PersonalFM.ExitFm();
                else
                    _backgroundTasks.Forget(_playback.MovePreviousAndPlayAsync(), "keyboard previous track");
                return true;
            case KeyboardShortcutAction.NextTrack:
                _backgroundTasks.Forget(_playback.MoveNextAndPlayAsync(true), "keyboard next track");
                return true;
            case KeyboardShortcutAction.SeekBackward:
            case KeyboardShortcutAction.SeekForward:
            {
                var target = _playbackState.Position +
                             (action == KeyboardShortcutAction.SeekForward ? SeekStep : -SeekStep);
                if (target < TimeSpan.Zero) target = TimeSpan.Zero;
                if (_playbackState.Duration > TimeSpan.Zero && target > _playbackState.Duration)
                    target = _playbackState.Duration;
                _backgroundTasks.Forget(_playback.SeekAsync(target), "keyboard seek");
                return true;
            }
            case KeyboardShortcutAction.VolumeUp:
            case KeyboardShortcutAction.VolumeDown:
            {
                var current = Math.Round(_playback.Volume * 100);
                var next = current + (action == KeyboardShortcutAction.VolumeUp ? VolumeStep : -VolumeStep);
                _playback.Volume = Math.Clamp(next, 0, 100) / 100d;
                return true;
            }
            case KeyboardShortcutAction.ToggleMute:
                if (!_player.IsInitialized) return false;
                _player.IsMuted = !_player.IsMuted;
                MuteChanged?.Invoke(this, EventArgs.Empty);
                return true;
            case KeyboardShortcutAction.ToggleLike:
                _auth.LikeSong();
                return true;
            case KeyboardShortcutAction.ToggleExpandedPlayer:
                if (_surface.IsExpanded)
                    _surface.Collapse();
                else
                    _surface.Expand();
                return true;
            case KeyboardShortcutAction.FocusSearch:
                if (_shellHost.SearchBox is not { } searchBox) return false;
                if (_surface.IsExpanded) _surface.Collapse();
                return searchBox.FocusSearch();
            case KeyboardShortcutAction.ToggleFullScreen:
                if (_attachedWindow is null) return false;
                _attachedWindow.WindowState = _attachedWindow.WindowState == WindowState.FullScreen
                    ? WindowState.Normal
                    : WindowState.FullScreen;
                return true;
        }

        return false;
    }
}
