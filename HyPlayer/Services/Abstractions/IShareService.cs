using System;

namespace HyPlayer.Services.Abstractions;

/// <summary>
/// Opens the platform share UI for application content.
/// </summary>
public interface IShareService
{
    bool IsSupported { get; }

    /// <summary>
    /// Shares a web link from the application's main window.
    /// </summary>
    void ShowWebLink(Uri webLink, string title, string? description = null);
}
