// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Microsoft.Toolkit.Uwp.UI
{
    /// <summary>
    /// Provides methods and tools to cache files in a folder
    /// </summary>
    public class ImageCache : CacheBase<Bitmap>
    {
        /// <summary>
        /// Private singleton field.
        /// </summary>
        [ThreadStatic]
        private static ImageCache _instance;

        /// <summary>
        /// Gets public singleton property.
        /// </summary>
        public static ImageCache Instance => _instance ?? (_instance = new ImageCache());

        /// <summary>
        /// Initializes a new instance of the <see cref="ImageCache"/> class.
        /// </summary>
        public ImageCache()
        {
        }

        /// <summary>
        /// Cache specific hooks to process items from HTTP response
        /// </summary>
        /// <param name="stream">input stream</param>
        /// <param name="initializerKeyValues">key value pairs used when initializing instance of generic type</param>
        /// <returns>awaitable task</returns>
        protected override Task<Bitmap> InitializeTypeAsync(Stream stream, List<KeyValuePair<string, object>> initializerKeyValues = null)
        {
            if (stream.Length == 0)
            {
                throw new FileNotFoundException();
            }

            // UWP 版通过反射把 DecodePixelWidth/DecodePixelHeight 设置到 BitmapImage 上；
            // Avalonia 的 Bitmap 不可变，在解码时直接按尺寸解码，同时避免反射以保持 AOT 安全。
            var decodePixelWidth = 0;
            var decodePixelHeight = 0;

            if (initializerKeyValues != null)
            {
                foreach (var kvp in initializerKeyValues)
                {
                    if (kvp.Value is int value)
                    {
                        if (kvp.Key == "DecodePixelWidth")
                        {
                            decodePixelWidth = value;
                        }
                        else if (kvp.Key == "DecodePixelHeight")
                        {
                            decodePixelHeight = value;
                        }
                    }
                }
            }

            Bitmap image;
            if (decodePixelWidth > 0)
            {
                image = Bitmap.DecodeToWidth(stream, decodePixelWidth);
            }
            else if (decodePixelHeight > 0)
            {
                image = Bitmap.DecodeToHeight(stream, decodePixelHeight);
            }
            else
            {
                image = new Bitmap(stream);
            }

            return Task.FromResult(image);
        }

        /// <summary>
        /// Cache specific hooks to process items from HTTP response
        /// </summary>
        /// <param name="baseFile">Cached file path.</param>
        /// <param name="initializerKeyValues">key value pairs used when initializing instance of generic type</param>
        /// <returns>awaitable task</returns>
        protected override async Task<Bitmap> InitializeTypeAsync(string baseFile, List<KeyValuePair<string, object>> initializerKeyValues = null)
        {
            using (var stream = File.OpenRead(baseFile))
            {
                return await InitializeTypeAsync(stream, initializerKeyValues).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Override-able method that checks whether file is valid or not.
        /// </summary>
        /// <param name="file">Cached file path.</param>
        /// <param name="duration">cache duration</param>
        /// <param name="treatNullFileAsOutOfDate">option to mark uninitialized file as expired</param>
        /// <returns>bool indicate whether file has expired or not</returns>
        protected override Task<bool> IsFileOutOfDateAsync(string file, TimeSpan duration, bool treatNullFileAsOutOfDate = true)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            {
                return Task.FromResult(treatNullFileAsOutOfDate);
            }

            var fileInfo = new FileInfo(file);
            return Task.FromResult(
                fileInfo.Length == 0 || DateTime.UtcNow - fileInfo.LastAccessTimeUtc > duration);
        }
    }
}
