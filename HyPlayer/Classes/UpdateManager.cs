using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Services.Abstractions;
using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace HyPlayer.Classes;

public static class UpdateManager
{
    public class RemoteVersionResult
    {
        public UpdateSource UpdateSource { get; set; }
        public bool IsMandatory { get; set; }
#nullable enable
        public Version? Version { get; set; }
        public string? UpdateLog { get; set; }
        public DateTime? UpdateTime { get; set; }
#nullable restore
        public string DownloadLink { get; set; }
    }

    public static async Task<RemoteVersionResult> GetVersionFromStore()
    {
        var update = await Ioc.Default.GetRequiredService<IStoreUpdateService>().GetUpdateAsync();
        return new RemoteVersionResult
        {
            UpdateSource = UpdateSource.MicrosoftStore,
            IsMandatory = update.IsMandatory,
            Version = update.Version,
            UpdateLog = update.UpdateLog,
            DownloadLink = update.DownloadLink,
        };
    }

    public class LatestApplicationUpdate
    {
        [JsonPropertyName("version")]
        public string Version { get; set; }
        [JsonPropertyName("date")]
        public DateTime Date { get; set; }
        [JsonPropertyName("mandatory")]
        public bool Mandatory { get; set; }
        [JsonPropertyName("downloadUrl")]
        public string DownloadUrl { get; set; }
        [JsonPropertyName("updateLog")]
        public string UpdateLog { get; set; }
        [JsonPropertyName("size")]
        public int Size { get; set; }
    }
    public class GitHubReleaseResponse
    {
        [JsonPropertyName("html_url")]
        public string Url { get; set; }
        [JsonPropertyName("tag_name")]
        public string Tag { get; set; }
        [JsonPropertyName("updated_at")]
        public DateTime UpdateTime { get; set; }
        [JsonPropertyName("body")]
        public string Body { get; set; }
    }

    public static async Task<RemoteVersionResult> GetVersionFromGitHub(UpdateSource source)
    {
        using var message = new HttpRequestMessage()
        {
            RequestUri = new Uri($"https://api.github.com/repos/HyPlayer/HyPlayer/releases/{source switch
            {
                UpdateSource.GitHub => "latest",
                UpdateSource.CI => "tags/actions-build",
                _ => "latest"
            }}"),
            Method = HttpMethod.Get
        };
        message.Headers.Add("User-Agent", "HyPlayer-Update-Client");
        using var versionsResponse = await Ioc.Default.GetRequiredService<HttpClient>().SendAsync(message);
        if (!versionsResponse.IsSuccessStatusCode)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("获取更新失败", $"HTTP状态码:{versionsResponse.StatusCode}");
        }
        var resp = await versionsResponse.Content.ReadAsStringAsync();
        var versionResp =
            JsonSerializer.Deserialize<GitHubReleaseResponse>(resp, JsonDefaults.Options);
        var version = Version.TryParse(versionResp?.Tag, out var versionResult);
        return new RemoteVersionResult
        {
            UpdateSource = source,
            IsMandatory = false,
            Version = versionResult,
            DownloadLink = versionResp?.Url,
            UpdateLog = versionResp?.Body ?? "",
            UpdateTime = versionResp?.UpdateTime
        };
    }

    public static async Task<RemoteVersionResult> GetVersionFromSelfhost(UpdateSource source)
    {
        using var versionsResponse = await Ioc.Default.GetRequiredService<HttpClient>().GetAsync(
            new Uri($"https://hyplayer.kengwang.com.cn/Channel/{(source switch
            {
                UpdateSource.Release => 3,
                UpdateSource.Canary => 2,
                _ => 3,
            })}/latest"));
        if (!versionsResponse.IsSuccessStatusCode)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("获取更新失败", $"HTTP状态码:{versionsResponse.StatusCode}");
        }
        var resp = await versionsResponse.Content.ReadAsStringAsync();
        var versionResp =
            JsonSerializer.Deserialize<LatestApplicationUpdate>(resp, JsonDefaults.Options);
        return new RemoteVersionResult
        {
            UpdateSource = source,
            IsMandatory = versionResp?.Mandatory ?? false,
            Version = Version.Parse(versionResp?.Version ?? ""),
            DownloadLink = versionResp?.DownloadUrl,
            UpdateLog = versionResp?.UpdateLog ?? "",
            UpdateTime = versionResp.Date
        };
    }

    public static async Task<RemoteVersionResult> GetRemoteVersion(UpdateSource updateSource)
    {
        return updateSource switch
        {
            UpdateSource.MicrosoftStore => await GetVersionFromStore(),
            UpdateSource.CI => await GetVersionFromGitHub(updateSource),
            UpdateSource.GitHub => await GetVersionFromGitHub(updateSource),
            _ => await GetVersionFromSelfhost(updateSource)
        };
    }

    public static Task PopupVersionCheck(bool isStartup = false)
    {
        return Task.Run(async () =>
        {
            var updateSource = (UpdateSource)Ioc.Default.GetRequiredService<Setting>().UpdateSource;
            if (updateSource == UpdateSource.MicrosoftStore &&
                !Ioc.Default.GetRequiredService<IStoreUpdateService>().IsSupported)
            {
                Ioc.Default.GetRequiredService<INotificationService>()
                    .ShowMessage("当前平台不支持 Microsoft Store 更新", "请在设置中选择其他更新来源");
                return;
            }

            var remoteResult = await GetRemoteVersion(updateSource);
            var localVersion = typeof(UpdateManager).Assembly.GetName().Version ?? new Version();
            var title = "发现新版本";
            if (remoteResult.Version == null || remoteResult.Version <= localVersion)
            {
                if (isStartup) return;
                title = "你已是最新版";
            }

            var message = remoteResult.UpdateLog +
            "\r\n最新版本: " + remoteResult.Version +
            "\r\n更新时间: " + remoteResult.UpdateTime.ToString() +
            "\r\n当前版本: " + localVersion +
            (remoteResult.IsMandatory ? "\r\n此版本为重要更新, 建议更新" : "");
            if (isStartup)
            {
                Ioc.Default.GetRequiredService<INotificationService>().ShowMessage(title, message);
            }
            else
            {
                _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(async () =>
                {
                    FAContentDialog contentDialog = new()
                    {
                        Title = title,
                        Content = message,
                        PrimaryButtonText = "更新"
                    };
                    contentDialog.PrimaryButtonClick += async (_, _) =>
                    {
                        var mainWindow = (Application.Current?.ApplicationLifetime as
                            IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                        if (mainWindow?.Launcher is not { } launcher ||
                            !await launcher.LaunchUriAsync(new Uri(remoteResult.DownloadLink)))
                        {
                            Ioc.Default.GetRequiredService<INotificationService>()
                                .ShowMessage("无法打开更新链接", "当前平台未能启动默认浏览器");
                        }
                    };
                    contentDialog.CloseButtonText = "取消";
                    await contentDialog.ShowAsync();
                });
            }
        });

    }

    public static async Task GetUserCanaryChannelAvailability(string userEmail)
    {
        var userResp = await Ioc.Default.GetRequiredService<HttpClient>().GetAsync(new Uri($"https://hyplayer.kengwang.com.cn/user/email/{userEmail}"));
        if (userResp.IsSuccessStatusCode)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("Canary版本已解锁", "感谢您参加HyPlayer测试\nCanary版本现已解锁\n请到“关于”页面检测更新");
            Ioc.Default.GetRequiredService<Setting>().canaryChannelAvailability = true;
        }
        else
        {
            Ioc.Default.GetRequiredService<Setting>().canaryChannelAvailability = false;
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("未搜索到邮箱", "未搜索到此邮箱,请检查此邮箱是否是申请内测通道所使用的邮箱。\nCanary通道未能解锁");
            if (Ioc.Default.GetRequiredService<Setting>().UpdateSource == UpdateSource.Canary) Ioc.Default.GetRequiredService<Setting>().UpdateSource = UpdateSource.Release;
        }
    }
}
