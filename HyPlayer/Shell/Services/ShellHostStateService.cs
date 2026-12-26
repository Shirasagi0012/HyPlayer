#nullable enable
using HyPlayer.Shell.Search;

namespace HyPlayer.Shell.Services;

public sealed class ShellHostStateService : IShellHostStateService
{
    public ShellSearchBox? SearchBox { get; set; }

    public void ClearReference(ShellSearchBox owner)
    {
        if (ReferenceEquals(SearchBox, owner)) SearchBox = null;
    }
}
