using System.Threading.Tasks;
using HyPlayer.Domain.Navigation;

namespace HyPlayer.Application.Navigation;

/// <summary>
/// Cross-platform route navigation contract implemented by the Shell navigator.
/// </summary>
public interface IAppRouteNavigator
{
    Task NavigateAsync(AppRoute route);
}
