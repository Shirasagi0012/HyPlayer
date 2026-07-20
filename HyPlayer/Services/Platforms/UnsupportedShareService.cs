using System;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services.Platforms;

public sealed class UnsupportedShareService : IShareService
{
    public bool IsSupported => false;

    public void ShowWebLink(Uri webLink, string title, string? description = null) =>
        throw new PlatformNotSupportedException("The system share UI is not available on this platform.");
}
