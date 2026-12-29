#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Features.Settings.Services;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Playback.Abstractions.Interfaces;

namespace HyPlayer.WinDesktop.Playback;

public sealed class WindowsDolbyDecodeTester : IDolbyDecodeTester
{
    private readonly NeteaseSongUrlResolver _resolver;

    public WindowsDolbyDecodeTester(NeteaseSongUrlResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public bool IsSupported => true;

    public Task<string> TestDecodeAsync(string deviceId, CancellationToken ct = default) =>
        DolbyDecodeTest.RunAsync(_resolver, deviceId ?? string.Empty, ct);
}
