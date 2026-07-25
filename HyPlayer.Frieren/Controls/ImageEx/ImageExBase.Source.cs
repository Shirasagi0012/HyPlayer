// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Microsoft.Toolkit.Uwp.UI;

namespace Microsoft.Toolkit.Uwp.UI.Controls
{
    /// <summary>
    /// Base code for ImageEx
    /// </summary>
    public partial class ImageExBase
    {
        /// <summary>
        /// Identifies the <see cref="Source"/> styled property.
        /// </summary>
        public static readonly StyledProperty<object> SourceProperty =
            AvaloniaProperty.Register<ImageExBase, object>(nameof(Source));

        // UWP 版在未启用缓存时依赖平台 BitmapImage 直接下载 http 图片；
        // Avalonia 的 Bitmap 不支持 URL，因此非缓存路径也在这里显式异步下载。
        private static readonly HttpClient HttpClient = new HttpClient();

        //// Used to track if we get a new request, so we can cancel any potential custom cache loading.
        private CancellationTokenSource _tokenSource;

        /// <summary>
        /// Gets or sets the source used by the image.
        /// Accepts an <see cref="IImage"/>, an absolute or relative uri string, or a <see cref="Uri"/>.
        /// </summary>
        public object Source
        {
            get { return GetValue(SourceProperty); }
            set { SetValue(SourceProperty, value); }
        }

        private static bool IsHttpUri(Uri uri)
        {
            return uri.IsAbsoluteUri && (uri.Scheme == "http" || uri.Scheme == "https");
        }

        /// <summary>
        /// Method to call to assign an <see cref="IImage"/> value to the underlying <see cref="Image"/> powering <see cref="ImageExBase"/>.
        /// </summary>
        /// <param name="source"><see cref="IImage"/> to assign to the image.</param>
        private void AttachSource(IImage source)
        {
            // Avalonia 的 Image 没有 ImageOpened/ImageFailed 事件；源由本控件自行解码，
            // 因此成功/失败状态在解码与赋值处直接确定。
            if (Image != null)
            {
                Image.Source = source;
            }

            if (source == null)
            {
                GoToState(UnloadedState);
            }
            else
            {
                OnImageOpened();
            }
        }

        private async void SetSource(object source)
        {
            if (!IsInitialized)
            {
                return;
            }

            _tokenSource?.Cancel();

            _tokenSource = new CancellationTokenSource();

            var token = _tokenSource.Token;

            AttachSource(null);

            if (source == null)
            {
                return;
            }

            GoToState(LoadingState);

            if (source is IImage imageSource)
            {
                AttachSource(imageSource);

                return;
            }

            var uri = source as Uri;
            if (uri == null)
            {
                var url = source as string ?? source.ToString();
                if (!Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out uri))
                {
                    OnImageFailed(new UriFormatException("Invalid uri specified."));
                    return;
                }
            }

            try
            {
                await LoadImageAsync(uri, token);
            }
            catch (OperationCanceledException)
            {
                // nothing to do as cancellation has been requested.
            }
            catch (Exception e)
            {
                OnImageFailed(e);
            }
        }

        private async Task LoadImageAsync(Uri imageUri, CancellationToken token)
        {
            if (imageUri == null)
            {
                return;
            }

            if (IsHttpUri(imageUri))
            {
                IImage img;
                if (IsCacheEnabled)
                {
                    img = await ProvideCachedResourceAsync(imageUri, token);
                }
                else
                {
                    img = await DownloadImageAsync(imageUri, token);
                }

                token.ThrowIfCancellationRequested();
                AttachSource(img);
            }
            else if (string.Equals(imageUri.Scheme, "data", StringComparison.OrdinalIgnoreCase))
            {
                var source = imageUri.OriginalString;
                const string base64Head = "base64,";
                var index = source.IndexOf(base64Head);
                if (index < 0)
                {
                    throw new UriFormatException("Invalid data uri specified.");
                }

                var bytes = Convert.FromBase64String(source.Substring(index + base64Head.Length));
                using (var ms = new MemoryStream(bytes))
                {
                    var bitmap = DecodeBitmap(ms);

                    token.ThrowIfCancellationRequested();
                    AttachSource(bitmap);
                }
            }
            else
            {
                if (imageUri.IsFile)
                {
                    using (var stream = File.OpenRead(imageUri.LocalPath))
                    {
                        var fileBitmap = DecodeBitmap(stream);

                        token.ThrowIfCancellationRequested();
                        AttachSource(fileBitmap);
                    }

                    return;
                }

                // UWP 相对路径与 ms-appx:/// 都相对于应用包解析；
                // 这里映射为 HyPlayer 程序集的 avares 资源。
                var assetUri = ToAssetUri(imageUri);

                using (var stream = AssetLoader.Open(assetUri))
                {
                    var bitmap = DecodeBitmap(stream);

                    token.ThrowIfCancellationRequested();
                    AttachSource(bitmap);
                }
            }
        }

        private static Uri ToAssetUri(Uri uri)
        {
            if (uri.IsAbsoluteUri)
            {
                if (string.Equals(uri.Scheme, "ms-appx", StringComparison.OrdinalIgnoreCase))
                {
                    return new Uri("avares://HyPlayer" + uri.AbsolutePath);
                }

                if (string.Equals(uri.Scheme, "avares", StringComparison.OrdinalIgnoreCase))
                {
                    return uri;
                }

                throw new UriFormatException("Unsupported uri scheme: " + uri.Scheme);
            }

            return new Uri("avares://HyPlayer/" + uri.OriginalString.TrimStart('/'));
        }

        private IImage DecodeBitmap(Stream stream)
        {
            if (DecodePixelWidth > 0)
            {
                return Bitmap.DecodeToWidth(stream, DecodePixelWidth);
            }

            if (DecodePixelHeight > 0)
            {
                return Bitmap.DecodeToHeight(stream, DecodePixelHeight);
            }

            return new Bitmap(stream);
        }

        private async Task<IImage> DownloadImageAsync(Uri imageUri, CancellationToken token)
        {
            using (var stream = await HttpClient.GetStreamAsync(imageUri, token))
            {
                using (var ms = new MemoryStream())
                {
                    await stream.CopyToAsync(ms, token);
                    ms.Position = 0;
                    return DecodeBitmap(ms);
                }
            }
        }

        /// <summary>
        /// This method is provided in case a developer would like their own custom caching strategy for <see cref="ImageExBase"/>.
        /// By default it uses the disk and in-memory <see cref="ImageCache"/> ported from the UWP toolkit.
        /// This method should return an <see cref="IImage"/> value of the image specified by the provided uri parameter.
        /// A <see cref="CancellationToken"/> is provided in case the current request is invalidated
        /// (e.g. the container is recycled before the original image is loaded).
        /// </summary>
        /// <param name="imageUri"><see cref="Uri"/> of the image to load from the cache.</param>
        /// <param name="token">A <see cref="CancellationToken"/> which is used to signal when the current request is outdated.</param>
        /// <returns><see cref="Task"/></returns>
        protected virtual async Task<IImage> ProvideCachedResourceAsync(Uri imageUri, CancellationToken token)
        {
            var propValues = new List<KeyValuePair<string, object>>();

            if (DecodePixelHeight > 0)
            {
                propValues.Add(new KeyValuePair<string, object>(nameof(DecodePixelHeight), DecodePixelHeight));
            }

            if (DecodePixelWidth > 0)
            {
                propValues.Add(new KeyValuePair<string, object>(nameof(DecodePixelWidth), DecodePixelWidth));
            }

            return await ImageCache.Instance.GetFromCacheAsync(imageUri, true, token, propValues);
        }
    }
}
