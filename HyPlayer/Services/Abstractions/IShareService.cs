using System;

namespace HyPlayer.Services.Abstractions;

/// <summary>
/// Opens the platform share UI for application content.
/// </summary>
public interface IShareService
{
    /// <summary>
    /// Shares a web link from the application's main window.
    /// </summary>
    void ShowWebLink(Uri webLink, string title, string? description = null);
}
