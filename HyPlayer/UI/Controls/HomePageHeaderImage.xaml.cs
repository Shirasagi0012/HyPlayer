#nullable enable
using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.UI.Controls;

public sealed partial class HomePageHeaderImage : UserControl
{
    private const string BingBaseUrl = "https://www.bing.com";
    private const string BingDailyImageEndpoint =
        BingBaseUrl + "/HPImageArchive.aspx?format=js&idx=0&n=1&mkt=zh-CN";
    private const string CachedImageUrlKey = "Home.BingDailyImage.Url";
    private const string CachedCopyrightKey = "Home.BingDailyImage.Copyright";
    private const string CachedCopyrightUrlKey = "Home.BingDailyImage.CopyrightUrl";

    private readonly HttpClient _httpClient = Ioc.Default.GetRequiredService<HttpClient>();
    private readonly UISettings _uiSettings = Ioc.Default.GetRequiredService<UISettings>();
    private CancellationTokenSource? _imageLoadCancellation;
    private Uri? _copyrightUri;

    public HomePageHeaderImage()
    {
        InitializeComponent();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _imageLoadCancellation?.Cancel();
        _imageLoadCancellation?.Dispose();
        _imageLoadCancellation = new CancellationTokenSource();
        _ = LoadBingDailyImageAsync(_imageLoadCancellation.Token);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _imageLoadCancellation?.Cancel();
        _imageLoadCancellation?.Dispose();
        _imageLoadCancellation = null;
    }

    private async Task LoadBingDailyImageAsync(CancellationToken cancellationToken)
    {
        if (_uiSettings.NoImage)
        {
            HeroImage.Source = null;
            CopyrightInfoButton.IsVisible = false;
            return;
        }

        BingDailyImage? dailyImage = null;
        try
        {
            using var response = await _httpClient.GetAsync(BingDailyImageEndpoint, cancellationToken);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            dailyImage = ParseBingDailyImage(json);
            if (dailyImage is not null)
                CacheDailyImage(dailyImage);
            else
                dailyImage = GetCachedDailyImage();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            dailyImage = GetCachedDailyImage();
        }

        if (cancellationToken.IsCancellationRequested || dailyImage is null)
            return;

        HeroImage.Source = dailyImage.ImageUri;
        ToolTip.SetTip(CopyrightInfoButton, $"Bing 每日一图 · {dailyImage.Copyright}");
        _copyrightUri = dailyImage.CopyrightUri;
        CopyrightInfoButton.IsVisible = true;
    }

    private static BingDailyImage? ParseBingDailyImage(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("images", out var images) ||
            images.ValueKind != JsonValueKind.Array || images.GetArrayLength() == 0)
            return null;

        var image = images[0];
        if (!image.TryGetProperty("url", out var urlElement))
            return null;

        var imageUri = ResolveBingUri(urlElement.GetString());
        if (imageUri is null)
            return null;

        var copyright = image.TryGetProperty("copyright", out var copyrightElement)
            ? copyrightElement.GetString()
            : null;
        var copyrightUri = image.TryGetProperty("copyrightlink", out var copyrightLinkElement)
            ? ResolveBingUri(copyrightLinkElement.GetString())
            : null;

        return new BingDailyImage(imageUri,
            string.IsNullOrWhiteSpace(copyright) ? "图片版权信息由 Bing 提供" : copyright,
            copyrightUri);
    }

    private static Uri? ResolveBingUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        // On Linux/macOS, Uri.TryCreate("/th?id=...", UriKind.Absolute) parses leading '/' as a file:// URI.
        // Only treat the input as already-absolute when it uses http:// or https://.
        if (Uri.TryCreate(value, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme == Uri.UriSchemeHttp || absoluteUri.Scheme == Uri.UriSchemeHttps))
            return absoluteUri;

        if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return null;

        return Uri.TryCreate(new Uri(BingBaseUrl), value, out var resolvedUri) &&
               (resolvedUri.Scheme == Uri.UriSchemeHttp || resolvedUri.Scheme == Uri.UriSchemeHttps)
            ? resolvedUri
            : null;
    }

    private static void CacheDailyImage(BingDailyImage dailyImage)
    {
        var store = AppData.Current.LocalSettings;
        store.Set(CachedImageUrlKey, dailyImage.ImageUri.AbsoluteUri);
        store.Set(CachedCopyrightKey, dailyImage.Copyright);
        store.Set(CachedCopyrightUrlKey, dailyImage.CopyrightUri?.AbsoluteUri ?? string.Empty);
    }

    private static BingDailyImage? GetCachedDailyImage()
    {
        var store = AppData.Current.LocalSettings;
        var imageUri = ResolveBingUri(store.TryGet<string>(CachedImageUrlKey, out var url) ? url : null);
        if (imageUri is null)
            return null;

        var copyright = store.TryGet<string>(CachedCopyrightKey, out var cp) ? cp : null;
        var copyrightUri = ResolveBingUri(store.TryGet<string>(CachedCopyrightUrlKey, out var cpUrl) ? cpUrl : null);
        return new BingDailyImage(imageUri,
            string.IsNullOrWhiteSpace(copyright) ? "图片版权信息由 Bing 提供" : copyright,
            copyrightUri);
    }

    private async void OnCopyrightClick(object? sender, RoutedEventArgs e)
    {
        if (_copyrightUri is not null)
            await AvaloniaPlatformBridge.TryLaunchUriAsync(_copyrightUri);
    }

    private sealed record BingDailyImage(Uri ImageUri, string Copyright, Uri? CopyrightUri);
}
