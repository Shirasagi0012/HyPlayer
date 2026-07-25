// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Avalonia;
using Avalonia.Media;

namespace Microsoft.Toolkit.Uwp.UI.Controls
{
    /// <summary>
    /// Base code for ImageEx
    /// </summary>
    public partial class ImageExBase
    {
        /// <summary>
        /// Identifies the <see cref="PlaceholderSource"/> styled property.
        /// </summary>
        public static readonly StyledProperty<IImage> PlaceholderSourceProperty =
            AvaloniaProperty.Register<ImageExBase, IImage>(nameof(PlaceholderSource));

        /// <summary>
        /// Identifies the <see cref="PlaceholderStretch"/> styled property.
        /// </summary>
        public static readonly StyledProperty<Stretch> PlaceholderStretchProperty =
            AvaloniaProperty.Register<ImageExBase, Stretch>(nameof(PlaceholderStretch));

        /// <summary>
        /// Gets or sets the placeholder source.
        /// </summary>
        /// <value>
        /// The placeholder source.
        /// </value>
        public IImage PlaceholderSource
        {
            get { return GetValue(PlaceholderSourceProperty); }
            set { SetValue(PlaceholderSourceProperty, value); }
        }

        /// <summary>
        /// Invoked when Placeholder source has changed
        /// </summary>
        /// <param name="e">Event args</param>
        protected virtual void OnPlaceholderSourceChanged(AvaloniaPropertyChangedEventArgs e)
        {
        }

        /// <summary>
        /// Gets or sets the placeholder stretch.
        /// </summary>
        /// <value>
        /// The placeholder stretch.
        /// </value>
        public Stretch PlaceholderStretch
        {
            get { return GetValue(PlaceholderStretchProperty); }
            set { SetValue(PlaceholderStretchProperty, value); }
        }
    }
}
