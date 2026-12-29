#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace HyPlayer.WinDesktop.Playback;

public sealed class WindowsAudioDeviceProvider : IAudioDeviceProvider
{
    public bool IsSupported => true;

    public async Task<IReadOnlyList<AudioRenderDeviceInfo>> GetRenderDevicesAsync(CancellationToken ct = default)
    {
        var defaultId = string.Empty;
        try
        {
            defaultId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default) ?? string.Empty;
        }
        catch
        {
        }

        var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender).AsTask(ct).ConfigureAwait(false);
        var list = new List<AudioRenderDeviceInfo>(devices.Count);
        foreach (var device in devices)
        {
            if (!device.IsEnabled) continue;
            list.Add(new AudioRenderDeviceInfo(
                device.Id,
                device.Name,
                string.Equals(device.Id, defaultId, StringComparison.OrdinalIgnoreCase)));
        }

        return list;
    }

    public async Task<string?> GetDeviceDisplayNameAsync(string deviceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return null;

        try
        {
            var info = await DeviceInformation.CreateFromIdAsync(deviceId).AsTask(ct).ConfigureAwait(false);
            return info?.Name;
        }
        catch
        {
            return null;
        }
    }
}
