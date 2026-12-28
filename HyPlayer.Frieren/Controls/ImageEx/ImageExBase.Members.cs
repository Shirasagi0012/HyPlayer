// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using Avalonia;
using Avalonia.Media;

namespace Microsoft.Toolkit.Uwp.UI.Controls
{
    /// <summary>
    /// Base Code for ImageEx
    /// </summary>
    public partial class ImageExBase
    {
        /// <summary>
        /// Identifies the <see cref="Stretch"/> styled property.
        /// </summary>
        public static readonly StyledProperty<Stretch> StretchProperty =
            AvaloniaProperty.Register<ImageExBase, Stretch>(nameof(Stretch), Stretch.Uniform);

        /// <summary>
        /// Identifies the <see cref="DecodePixelHeight"/> styled property.
        /// </summary>
        public static readonly StyledProperty<int> DecodePixelHeightProperty =
            AvaloniaProperty.Register<ImageExBase, int>(nameof(DecodePixelHeight));

        /// <summary>
        /// Identifies the <see cref="DecodePixelWidth"/> styled property.
        /// </summary>
        public static readonly StyledProperty<int> DecodePixelWidthProperty =
            AvaloniaProperty.Register<ImageExBase, int>(nameof(DecodePixelWidth));

        /// <summary>
        /// Identifies the <see cref="IsCacheEnabled"/> styled property.
        /// </summary>
        public static readonly StyledProperty<bool> IsCacheEnabledProperty =
            AvaloniaProperty.Register<ImageExBase, bool>(nameof(IsCacheEnabled));

        /// <summary>
        /// Identifies the <see cref="EnableLazyLoading"/> styled property.
        /// </summary>
        public static readonly StyledProperty<bool> EnableLazyLoadingProperty =
            AvaloniaProperty.Register<ImageExBase, bool>(nameof(EnableLazyLoading));

        /// <summary>
        /// Identifies the <see cref="LazyLoadingThreshold"/> styled property.
        /// </summary>
        public static readonly StyledProperty<double> LazyLoadingThresholdProperty =
            AvaloniaProperty.Register<ImageExBase, double>(nameof(LazyLoadingThreshold));

        // UWP 的 Control 自带 Background / BorderBrush / BorderThickness / CornerRadius，
        // Avalonia 12 的 TemplatedControl 同样内置这些属性，直接继承即可保持 XAML 契约。

        /// <summary>
        /// Event raised if the image failed loading.
        /// </summary>
        public event ImageExFailedEventHandler ImageExFailed;

        /// <summary>
        /// Event raised when the image is successfully loaded and opened.
        /// </summary>
        public event ImageExOpenedEventHandler ImageExOpened;

        /// <summary>
        /// Event raised when the control is initialized.
        /// </summary>
        public event EventHandler ImageExInitialized;

        /// <summary>
        /// Gets a value indicating whether control has been initialized.
        /// </summary>
        /// <remarks>
        /// 与 UWP 版一致，表示控件模板已应用、可以开始加载图片；
        /// 隐藏了 <see cref="Avalonia.StyledElement.IsInitialized"/>（XAML 加载语义）。
        /// </remarks>
        public new bool IsInitialized { get; private set; }

        /// <summary>
        /// Gets or sets DecodePixelHeight for underlying bitmap
        /// </summary>
        public int DecodePixelHeight
        {
            get { return GetValue(DecodePixelHeightProperty); }
            set { SetValue(DecodePixelHeightProperty, value); }
        }

        /// <summary>
        /// Gets or sets DecodePixelWidth for underlying bitmap
        /// </summary>
        public int DecodePixelWidth
        {
            get { return GetValue(DecodePixelWidthProperty); }
            set { SetValue(DecodePixelWidthProperty, value); }
        }

        /// <summary>
        /// Gets or sets the stretch behavior of the image
        /// </summary>
        public Stretch Stretch
        {
            get { return GetValue(StretchProperty); }
            set { SetValue(StretchProperty, value); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether gets or sets cache state
        /// </summary>
        public bool IsCacheEnabled
        {
            get { return GetValue(IsCacheEnabledProperty); }
            set { SetValue(IsCacheEnabledProperty, value); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether gets or sets is lazy loading enable.
        /// </summary>
        /// <remarks>
        /// PORT-TODO (Stage 1): 视口懒加载尚未在 Avalonia 版本中实现，
        /// 设置此属性当前没有任何效果，图片总是立即加载。
        /// </remarks>
        public bool EnableLazyLoading
        {
            get { return GetValue(EnableLazyLoadingProperty); }
            set { SetValue(EnableLazyLoadingProperty, value); }
        }

        /// <summary>
        /// Gets or sets a value indicating the threshold for triggering lazy loading.
        /// </summary>
        /// <remarks>
        /// PORT-TODO (Stage 1): 与 <see cref="EnableLazyLoading"/> 一样尚未实现，当前没有效果。
        /// </remarks>
        public double LazyLoadingThreshold
        {
            get { return GetValue(LazyLoadingThresholdProperty); }
            set { SetValue(LazyLoadingThresholdProperty, value); }
        }
    }
}
