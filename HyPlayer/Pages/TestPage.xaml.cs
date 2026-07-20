using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;
using HyPlayer.Services.Playback;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;


// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class TestPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();

    public static readonly StyledProperty<string> ResourceIdProperty =
        AvaloniaProperty.Register<TestPage, string>(nameof(ResourceId), "");

    private int _teachingTipIndex;

    static readonly List<KeyValuePair<string, WeakReference<Control>>> controlsReferences = [];

    static readonly Dictionary<Type, object?> typeParams = new()
    {
        [typeof(AlbumPage)] = "97767168",
        [typeof(ArtistPage)] = "159692",
        [typeof(Comments)] = "sg211277",
        // [typeof(CompactPlayerPage)] = null, // need new app window
        [typeof(DownloadPage)] = null,
        // [typeof(ExpandedPlayer)] = null,
        [typeof(History)] = null,
        [typeof(HomePage)] = null,
        [typeof(LocalMusicPage)] = null,
        [typeof(Me)] = null,
        [typeof(MusicCloudPage)] = null,
        [typeof(PageFavorite)] = null,
        [typeof(RadioPage)] = "793914432",
        [typeof(Search)] = "初音未来",
        [typeof(Settings)] = null,
        [typeof(SongListDetail)] = "897784673",
        [typeof(Welcome)] = null,
        [typeof(BlankPage)] = null,
    };

    public TestPage()
    {
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        TbAdditionalApiParameters.Text = JsonSerializer.Serialize(_setting.ApiAdditionalParameters, JsonDefaults.Options);
    }

    public string ResourceId
    {
        get => (string)GetValue(ResourceIdProperty);
        set => SetValue(ResourceIdProperty, value);
    }

    private void TestTeachingTip_OnClick(object? sender, RoutedEventArgs e)
    {
        _notification.ShowMessage("TestTeachingTip", _teachingTipIndex++.ToString());
    }

    private async void TestGCLeak_Click(object? sender, RoutedEventArgs e)
    {
        var leakCheckFrame = new FAFrame
        {
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Height = 500
        };
        MainStackPanel.Children.Insert(0, leakCheckFrame);
        leakCheckFrame.IsVisible = true;
        foreach (var (type, param) in typeParams)
        {
            leakCheckFrame.Navigate(type, param);
            await Task.Delay(500);
            if (leakCheckFrame.Content is Control page)
                controlsReferences.Add(new KeyValuePair<string, WeakReference<Control>>(
                    type.Name,
                    new WeakReference<Control>(page)));
            GC.Collect();
            await Task.Delay(5000);
        }
        MainStackPanel.Children.Remove(leakCheckFrame);
        _notification.ShowMessage("正在生成报告", "等待 GC 处理中");
        GC.Collect();
        await Task.Delay(5000);
        GC.Collect();
        var resultSb = new StringBuilder();
        foreach (var (name, reference) in controlsReferences)
        {
            resultSb.AppendLine(name + ": " + (reference.TryGetTarget(out _) ? "Alive" : "Collected"));
        }
        var result = resultSb.ToString();
        var contentDialog = new FAContentDialog
        {
            Title = "GC Leak Check Result",
            Content = new ScrollViewer
            {
                Content = new TextBlock
                {
                    Text = result,
                    FontSize = 14
                }
            },
            CloseButtonText = "OK"
        };
        _ = contentDialog.ShowAsync();
    }

    private void NavigateResourceId(object? sender, RoutedEventArgs e)
    {
        _ = Ioc.Default.GetRequiredService<INavigationService>().NavigateToResourceAsync(ResourceId);
    }

    private async void PlayResourceId(object? sender, RoutedEventArgs e)
    {
        var _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        _playlist.Clear();
        await _playlist.AppendNcSourceAsync(ResourceId);
    }

    private async void DumpDebugInfo_Click(object? sender, RoutedEventArgs e)
    {
        var _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
        var _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        var info = JsonSerializer.Serialize(new DumpInfo
        {
            CurrentSong = _state.NowPlayingItem,
            CurrentPlaySource = _playlist.PlaySourceId,
            CurrentUser = _auth.CurrentUser,
            DeviceId = AppData.Current.InstallationId.ToString(),
            IsInBackground = Ioc.Default.GetRequiredService<IUIStateService>().IsInBackground,
            IsLowCache = _setting.forceMemoryGarbage,
            ErrorMessageList = [.. Ioc.Default.GetRequiredService<IUIStateService>().ErrorMessageList.TakeLast(15)]
        }, JsonDefaults.Options);
        var filePath = AppData.Current.GetPath(
            AppDataArea.Cache,
            "dump-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid() + ".txt");
        await File.WriteAllTextAsync(filePath, info);
        Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
    }

    private void DisablePopUpButton_Click(object? sender, RoutedEventArgs e)
    {
        _setting.DisablePopUp = true;
    }

    private void ForceGC_Click(object? sender, RoutedEventArgs e)
    {
        GC.Collect();
    }

    private void SaveApiAdditionalParameters_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var result = JsonSerializer.Deserialize<AdditionalParameters>(TbAdditionalApiParameters.Text, JsonDefaults.Options);
            if (result != null)
            {
                _setting.ApiAdditionalParameters = result;
                _api.Option.AdditionalParameters = result;
                var authService = Ioc.Default.GetRequiredService<IAuthService>();
                authService.NotifyLoginCompleted();
                _notification.ShowMessage("成功设置API附加参数", "请重启应用以使更改生效");
            }
            else
            {
                throw new Exception("Invalid JSON");
            }
        }
        catch (Exception ex)
        {
            FAContentDialog dialog = new()
            {
                Title = "Error",
                Content = ex.Message,
                CloseButtonText = "OK"
            };
            _ = dialog.ShowAsync();
        }
    }
}
