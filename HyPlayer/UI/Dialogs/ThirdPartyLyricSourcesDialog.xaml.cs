#nullable enable
using System;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Domain.Settings;

namespace HyPlayer.UI.Dialogs;

public sealed partial class ThirdPartyLyricSourcesDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    public ThirdPartyLyricSourcesDialog()
    {
        InitializeComponent();
    }

    public LyricSettings Lyric { get; } = Ioc.Default.GetRequiredService<LyricSettings>();
}
