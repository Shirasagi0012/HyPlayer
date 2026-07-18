using Avalonia.Controls;

namespace HyPlayer;

/// <summary>
/// Temporary desktop root while the existing MainPage is migrated in place.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }
}
