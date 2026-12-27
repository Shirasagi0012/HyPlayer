#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Album;
using HyPlayer.Features.Artist;
using HyPlayer.Features.Comments;
using HyPlayer.Features.Downloads;
using HyPlayer.Features.Home;
using HyPlayer.Features.Library;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Playlist;
using HyPlayer.Features.Radio;
using HyPlayer.Features.Settings;
using HyPlayer.Features.User;
using HyPlayer.Features.Welcome;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Diagnostics;
using HyPlayer.Platform.Serialization;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Shell;

public sealed partial class TestPage : UserControl
{
    public static readonly StyledProperty<string> ResourceIdProperty =
        AvaloniaProperty.Register<TestPage, string>(nameof(ResourceId), string.Empty);

    private static readonly List<KeyValuePair<string, WeakReference<Control>>> _controlsReferences = [];

    private static readonly Dictionary<Type, object?> _typeParams = new()
    {
        [typeof(AlbumPage)] = "97767168",
        [typeof(ArtistPage)] = "159692",
        [typeof(Comments)] = "sg211277",
        [typeof(DownloadPage)] = null,
        [typeof(ExpandedPlayer.ExpandedPlayer)] = null,
        [typeof(HistoryPage)] = null,
        [typeof(HomePage)] = null,
        [typeof(LocalMusicPage)] = null,
        [typeof(Me)] = null,
        [typeof(MusicCloudPage)] = null,
        [typeof(PageFavorite)] = null,
        [typeof(RadioPage)] = "793914432",
        [typeof(Features.Search.Search)] = "初音未来",
        [typeof(Settings)] = null,
        [typeof(SongListDetail)] = "897784673",
        [typeof(Welcome)] = null,
        [typeof(BlankPage)] = null
    };

    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    private readonly IProviderAdditionalConfigurationProvidable _providerAdditionalConfiguration =
        Ioc.Default.GetRequiredService<IProviderAdditionalConfigurationProvidable>();

    private readonly ApiSettings _apiSettings = Ioc.Default.GetRequiredService<ApiSettings>();
    private readonly UISettings _uiSettings = Ioc.Default.GetRequiredService<UISettings>();

    private int _teachingTipIndex;

    public TestPage()
    {
        InitializeComponent();
        DataContext = this;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    public string ResourceId
    {
        get => GetValue(ResourceIdProperty);
        set => SetValue(ResourceIdProperty, value);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        TbAdditionalApiParameters.Text = _apiSettings.ApiAdditionalParametersJson;
    }

    private void TestTeachingTip_OnClick(object? sender, RoutedEventArgs e)
    {
        _notification.ShowMessage("TestTeachingTip", _teachingTipIndex++.ToString());
    }

    private async void TestGCLeak_Click(object? sender, RoutedEventArgs e)
    {
        if (!CanCollectForDiagnostics()) return;
        _controlsReferences.Clear();
        var leakCheckFrame = new FAFrame
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 500
        };
        MainStackPanel.Children.Insert(0, leakCheckFrame);
        leakCheckFrame.IsVisible = true;
        foreach (var (type, param) in _typeParams)
        {
            leakCheckFrame.Navigate(type, param);
            await Task.Delay(500);
            if (leakCheckFrame.Content is Control page)
            {
                _controlsReferences.Add(
                    new KeyValuePair<string, WeakReference<Control>>(type.Name, new WeakReference<Control>(page)));
            }
            if (CanCollectForDiagnostics()) GC.Collect();
            await Task.Delay(2000);
        }

        MainStackPanel.Children.Remove(leakCheckFrame);
        _notification.ShowMessage("正在生成报告", "等待 GC 处理中");
        if (CanCollectForDiagnostics()) GC.Collect();
        await Task.Delay(2000);
        if (CanCollectForDiagnostics()) GC.Collect();
        var resultSb = new StringBuilder();
        foreach (var (name, reference) in _controlsReferences)
            resultSb.AppendLine(name + ": " + (reference.TryGetTarget(out _) ? "Alive" : "Collected"));
        var contentDialog = new FAContentDialog
        {
            Title = "GC Leak Check Result",
            Content = new ScrollViewer
            {
                MaxHeight = 460,
                Content = new TextBlock
                {
                    Text = resultSb.ToString(),
                    FontSize = 14
                }
            },
            CloseButtonText = "OK"
        };
        _ = contentDialog.ShowAsync();
    }

    private void NavigateResourceId(object? sender, RoutedEventArgs e)
    {
        if (AppRoute.TryParseExternalResource(ResourceId, out var route))
            _ = Ioc.Default.GetRequiredService<IAppNavigator>().NavigateAsync(route);
    }

    private async void PlayResourceId(object? sender, RoutedEventArgs e)
    {
        if (MusicResource.TryParseExternalResource(ResourceId, out var resource))
            await Ioc.Default.GetRequiredService<IAppNavigator>().PlayAsync(resource);
    }

    private async void DumpDebugInfo_Click(object? sender, RoutedEventArgs e)
    {
        var state = Ioc.Default.GetRequiredService<PlaybackStateService>();
        var playCore = Ioc.Default.GetRequiredService<PlayCoreBase>();
        var info = JsonDefaults.Serialize(new DumpInfo
        {
            CurrentSong = state.NowPlayingSnapshot,
            CurrentPlaySource = playCore.PlaySourceId,
            CurrentUser = _auth.CurrentUser is not null
                ? new CommentUserInfo
                {
                    ActualId = _auth.CurrentUser.ActualId ?? string.Empty,
                    Name = _auth.CurrentUser.Name ?? string.Empty,
                    AvatarUrl = string.Empty,
                    Description = _auth.CurrentUser is IHasDescription descriptionProvider
                        ? descriptionProvider.Description ?? string.Empty
                        : string.Empty
                }
                : null,
            DeviceId = AppData.Current.InstallationId.ToString(),
            IsInBackground = Ioc.Default.GetRequiredService<IAppLifecycleStateService>().IsInBackground,
            ErrorMessageList =
                [.. Ioc.Default.GetRequiredService<IDiagnosticsStateService>().ErrorMessages.TakeLast(15)]
        });
        var dumpPath = AppData.Current.GetPath(
            AppDataArea.Cache,
            $"dump-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid()}.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(dumpPath)!);
        await File.WriteAllTextAsync(dumpPath, info);
        _notification.ShowMessage("已导出调试信息", dumpPath);
        _ = AvaloniaPlatformBridge.TryLaunchFilePathAsync(dumpPath);
    }

    private void DisablePopUpButton_Click(object? sender, RoutedEventArgs e)
    {
        _uiSettings.DisablePopUp = true;
    }

    private void ForceGC_Click(object? sender, RoutedEventArgs e)
    {
        if (CanCollectForDiagnostics()) GC.Collect();
    }

    private bool CanCollectForDiagnostics()
    {
        var state = Ioc.Default.GetRequiredService<PlaybackStateService>();
        if (!state.IsPlaying && !state.IsTransitioning) return true;
        _notification.ShowMessage("请先停止播放", "GC 诊断会暂停托管线程，请在播放器空闲时运行。");
        return false;
    }

    private void SaveApiAdditionalParameters_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var json = TbAdditionalApiParameters.Text ?? string.Empty;
            using var _ = JsonDocument.Parse(json);
            _apiSettings.ApiAdditionalParametersJson = json;
            _providerAdditionalConfiguration.ImportAdditionalConfiguration(json);
            var authService = Ioc.Default.GetRequiredService<IAuthService>();
            authService.NotifyLoginCompleted();
            _notification.ShowMessage("成功设置API附加参数", "请重启应用以使更改生效");
        }
        catch (Exception ex)
        {
            var dialog = new FAContentDialog
            {
                Title = "Error",
                Content = ex.Message,
                CloseButtonText = "OK"
            };
            _ = dialog.ShowAsync();
        }
    }
}
