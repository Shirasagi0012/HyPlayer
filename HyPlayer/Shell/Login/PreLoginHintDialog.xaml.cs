using System;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;

namespace HyPlayer.Shell.Login;

public sealed partial class PreLoginHintDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    public PreLoginHintDialog()
    {
        InitializeComponent();
    }

    public event Action? TutorialRequested;
    public event Action? RegisterDeviceRequested;

    private void TutorialLink_Click(object? sender, RoutedEventArgs e) =>
        TutorialRequested?.Invoke();

    private void RegisterLink_Click(object? sender, RoutedEventArgs e) =>
        RegisterDeviceRequested?.Invoke();
}
