using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.Threading.Tasks;

namespace HyPlayer.UWP.Chopin.Abstractions.Interfaces;

public interface IPlaybackSource : IDisposable
{
    string Name { get; set; }
    PlaybackMediaSource MediaSource { get; }
    PlaybackStatus PlaybackStatus { get; }
    TimeSpan Duration { get; }
    Task CreatePlaybackSource();
}
