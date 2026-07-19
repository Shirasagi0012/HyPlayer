using System;
using CommunityToolkit.Mvvm.DependencyInjection;

namespace HyPlayer.Classes;

public class UserDisplay
{
    private readonly NCUser _user;

    public UserDisplay(NCUser user)
    {
        _user = user;
    }

    public string UserName => _user.Name;
    public string Signature => _user.Signature;
    public Uri AvatarSource => Ioc.Default.GetRequiredService<Setting>().noImage
        ? new Uri("avares://HyPlayer/Assets/icon.png")
        : new Uri(_user.Avatar, UriKind.RelativeOrAbsolute);
}
