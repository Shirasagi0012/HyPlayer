#nullable enable
using HyPlayer.Shell.Search;

namespace HyPlayer.Shell.Services;

public interface IShellHostStateService
{
    ShellSearchBox? SearchBox { get; set; }
    void ClearReference(ShellSearchBox owner);
}
