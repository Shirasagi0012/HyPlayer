#region

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.DjChannel;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Services.Messages;

#endregion

namespace HyPlayer.Pages;

public sealed partial class RadioPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();

    private bool asc;
    private int i;
    private int page;
    private NCRadio Radio = null!;
    private Task? _programLoaderTask;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;

    public static readonly StyledProperty<bool> IsWideLayoutProperty =
        AvaloniaProperty.Register<RadioPage, bool>(nameof(IsWideLayout));

    public ObservableCollection<NCSong> Songs { get; } = [];

    public bool IsWideLayout
    {
        get => GetValue(IsWideLayoutProperty);
        set => SetValue(IsWideLayoutProperty, value);
    }

    public RadioPage()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
        SizeChanged += (_, args) => IsWideLayout = args.NewSize.Width >= 1024;
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_programLoaderTask is { IsCompleted: false })
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _programLoaderTask;
            }
            catch
            {
                //Ignore
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private async Task LoadProgram()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var json = await SimpleCacher.GetOrCreateCacheAsync(CacheType.RadioPrograms, Radio.Id + "_" + page + asc,
                async () =>
                {
                    var rest = await _api.RequestAsync(NeteaseApis.DjChannelProgramsApi,
                        new DjChannelProgramsRequest()
                        {
                            RadioId = Radio.Id,
                            Limit = 100,
                            Offset = page * 100,
                            Asc = asc
                        }, _cancellationToken);
                    if (rest.IsError && rest.Error?.ErrorCode == 405)
                    {
                        treashold = ++cooldownTime * 10;
                        page--;
                        _notification.ShowMessage("贪婪加载冷却", $"渐进加载速度过于快, 将在 {cooldownTime * 10} 秒后尝试继续加载, 正在清洗请求");
                        return null;
                    }
                    else if (rest.IsError)
                    {
                        _notification.ShowMessage("加载电台节目错误", rest.Error?.Message ?? "未知错误");
                        return null;
                    }

                    return rest.Value;
                });


        NextPage.IsVisible = json.Data?.More is true;
        foreach (var jToken in json.Data?.Programs ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var song = jToken.MapToNCFmItem();
            song.Order = i++;
            song.TrackId = i;
            Songs.Add(song);
        }
    }

    private async void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is string rid)
        {
            var json1 = await SimpleCacher.GetOrCreateCacheAsync(CacheType.RadioInfo, rid, async () =>
            {
                var json = await _api.RequestAsync(NeteaseApis.DjChannelDetailApi,
                    new DjChannelDetailRequest() { Id = rid }, _cancellationToken);
                if (json.IsError)
                {
                    _notification.ShowMessage("获取电台信息失败", json.Error?.Message ?? "未知错误");
                    return null;
                }

                return json.Value;
            });

            Radio = json1.RadioData.MapToNCRadio();
        }

        if (e.Parameter is NCRadio radio) Radio = radio;

        TextBoxRadioName.Text = Radio.Name;
        TextBoxDJ.Content = Radio.DJ.Name;
        TextBlockDesc.Text = Radio.Description;
        if (_setting.noImage)
        {
            ImageRect.Source = null;
        }
        else
        {
            ImageRect.Source = Radio.Cover + "?param=" + StaticSource.PICSIZE_SONGLIST_DETAIL_COVER;
        }

        Songs.Clear();
        SongContainer.ListSource = "rd" + Radio.Id;
        _programLoaderTask = LoadProgram();
        if (_setting.greedlyLoadPlayContainerItems)
            WeakReferenceMessenger.Default.Register<GlobalSecondTimerMessage>(this, (r, _) => ((RadioPage)r).GreedlyLoad());
    }

    int treashold = 3;
    int cooldownTime = 0;

    private void GreedlyLoad()
    {
        _ = _notification.InvokeOnUIThread(() =>
        {
            if (treashold > 10)
            {
                treashold--;
                return;
            }

            if (Songs.Count > 0 && NextPage.IsVisible && treashold-- <= 0)
            {
                LoadNextPage();
                treashold = 3;
            }
            else if (SongContainer.Songs!.Count > 0 && !NextPage.IsVisible)
            {
                WeakReferenceMessenger.Default.Unregister<GlobalSecondTimerMessage>(this);
            }
        });
    }

    private void NextPage_OnClickPage_OnClick(object? sender, RoutedEventArgs e) => LoadNextPage();

    private void LoadNextPage()
    {
        page++;
        _programLoaderTask = LoadProgram();
    }

    private async void ButtonPlayAll_OnClick(object? sender, RoutedEventArgs e)
    {
        var _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        await _playlist.AppendNcSourceAsync("rd" + Radio.Id);
        if (asc) _playlist.ReverseList();
        await _playlist.MoveToAsync(_playlist.Items.FirstOrDefault());
    }

    private void TextBoxDJ_OnTapped(object? sender, RoutedEventArgs routedEventArgs)
    {
        _navigation.Navigate(typeof(Me), Radio.DJ.Id);
    }

    private void Button_Click(object? sender, RoutedEventArgs e)
    {
        Songs.Clear();
        page = 0;
        i = 0;
        asc = !asc;
        _programLoaderTask = LoadProgram();
    }

    private async void BtnAddAll_Clicked(object? sender, RoutedEventArgs e)
    {
        var _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        await _playlist.AppendRadioListAsync(Radio.Id, asc);
    }

}
