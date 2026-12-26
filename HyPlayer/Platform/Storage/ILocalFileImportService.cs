using System.Collections.Generic;
using System.Threading.Tasks;
using HyPlayer.Platform.Playback.LocalProvider;

namespace HyPlayer.Platform.Storage;

/// <summary>
///     Handles local file picking and metadata extraction for playlist imports.
/// </summary>
public interface ILocalFileImportService
{
    /// <summary>Shows the local audio file picker and returns playable items.</summary>
    Task<IList<LocalSong>> PickLocalFilesAsync();

    /// <summary>Loads a single local audio file path as a playable item.</summary>
    Task<LocalSong> LoadFileAsync(string filePath, bool nocheck163 = false);
}
