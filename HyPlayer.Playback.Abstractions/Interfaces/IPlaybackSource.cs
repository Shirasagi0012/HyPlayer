using System;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Models;

namespace HyPlayer.Playback.Abstractions.Interfaces;

public interface IPlaybackSource : IDisposable
{
    string Name { get; set; }
    PlaybackMediaSource MediaSource { get; }
    PlaybackStatus PlaybackStatus { get; }
    TimeSpan Duration { get; }
    Task CreatePlaybackSource();
}
