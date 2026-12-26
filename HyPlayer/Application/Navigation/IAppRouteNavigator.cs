using System.Threading.Tasks;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;

namespace HyPlayer.Application.Navigation;

/// <summary>
/// Cross-platform route navigation and music resource playback contract implemented by the Shell navigator.
/// </summary>
public interface IAppRouteNavigator
{
    Task NavigateAsync(AppRoute route);
    Task PlayAsync(MusicResource resource);
    Task AppendAsync(MusicResource resource);
    void NavigateRefresh();
}
