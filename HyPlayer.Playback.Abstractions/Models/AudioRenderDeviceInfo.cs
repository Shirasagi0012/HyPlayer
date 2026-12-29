namespace HyPlayer.Playback.Abstractions.Models;

public sealed record AudioRenderDeviceInfo(string Id, string Name, bool IsDefault = false);
