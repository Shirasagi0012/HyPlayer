using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Shell;

/// <summary>
/// Shell 空白页；在 M2 阶段同时用于承接尚未迁移的 M3 业务页面路由占位。
/// </summary>
public sealed partial class BlankPage : UserControl
{
    public BlankPage()
    {
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is BlankPageRoutePlaceholder placeholder)
        {
            TitleText.Text = placeholder.Title;
            DescriptionText.Text = placeholder.Description;
        }
        else
        {
            TitleText.Text = string.Empty;
            DescriptionText.Text = string.Empty;
        }
    }
}
