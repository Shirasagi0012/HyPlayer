using System.Collections.Generic;
using System.Threading.Tasks;
using HyPlayer.Classes;

namespace HyPlayer.Services.Abstractions;

/// <summary>
/// Handles local file picking and metadata extraction for playlist imports.
/// </summary>
public interface ILocalFileImportService
{
    /// <summary>Shows the local audio file picker and returns playable items.</summary>
    Task<IList<HyPlayItem>> PickLocalFilesAsync();

    /// <summary>Loads a local file path as a playable item.</summary>
    Task<HyPlayItem> LoadLocalFileAsync(string filePath, bool nocheck163 = false);

}
