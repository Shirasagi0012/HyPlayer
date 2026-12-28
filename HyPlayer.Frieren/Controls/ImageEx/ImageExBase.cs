// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;

namespace Microsoft.Toolkit.Uwp.UI.Controls
{
    /// <summary>
    /// Base Code for ImageEx
    /// </summary>
    [TemplatePart(Name = PartImage, Type = typeof(Image))]
    [TemplatePart(Name = PartPlaceholderImage, Type = typeof(Image))]
    public abstract partial class ImageExBase : TemplatedControl
    {
        /// <summary>
        /// Image name in template
        /// </summary>
        protected const string PartImage = "Image";

        /// <summary>
        /// Placeholder image name in template
        /// </summary>
        protected const string PartPlaceholderImage = "PlaceholderImage";

        // Avalonia 没有 VisualStateManager，原 UWP CommonStates 视觉状态由伪类承载，
        // 状态名沿用 Loading / Loaded / Unloaded / Failed。
        protected const string LoadingState = ":loading";

        protected const string LoadedState = ":loaded";

        protected const string UnloadedState = ":unloaded";

        protected const string FailedState = ":failed";

        private string _currentState;

        /// <summary>
        /// Gets the backing image object
        /// </summary>
        protected Image Image { get; private set; }

        /// <summary>
        /// Gets the backing placeholder image object
        /// </summary>
        protected Image PlaceholderImage { get; private set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ImageExBase"/> class.
        /// </summary>
        public ImageExBase()
        {
        }

        /// <summary>
        /// Update the visual state of the control when its template is changed.
        /// </summary>
        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            Image = e.NameScope.Find<Image>(PartImage);
            PlaceholderImage = e.NameScope.Find<Image>(PartPlaceholderImage);

            IsInitialized = true;

            ImageExInitialized?.Invoke(this, EventArgs.Empty);

            SetSource(Source);
        }

        /// <inheritdoc/>
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == SourceProperty)
            {
                var oldValue = change.GetOldValue<object>();
                var newValue = change.GetNewValue<object>();
                if (oldValue == null || newValue == null || !oldValue.Equals(newValue))
                {
                    SetSource(newValue);
                }
            }
            else if (change.Property == PlaceholderSourceProperty)
            {
                OnPlaceholderSourceChanged(change);
            }
        }

        /// <summary>
        /// Switches the active pseudo-class replacing the UWP CommonStates visual states.
        /// </summary>
        /// <param name="state">Pseudo-class name to activate.</param>
        protected void GoToState(string state)
        {
            if (_currentState == state)
            {
                return;
            }

            if (_currentState != null)
            {
                PseudoClasses.Set(_currentState, false);
            }

            PseudoClasses.Set(state, true);
            _currentState = state;
        }

        /// <summary>
        /// Raised when the underlying image has been successfully loaded and attached.
        /// </summary>
        protected virtual void OnImageOpened()
        {
            GoToState(LoadedState);
            ImageExOpened?.Invoke(this, new ImageExOpenedEventArgs());
        }

        /// <summary>
        /// Raised when the underlying image failed loading.
        /// </summary>
        /// <param name="e">Exception that caused the failure.</param>
        protected virtual void OnImageFailed(Exception e)
        {
            GoToState(FailedState);
            ImageExFailed?.Invoke(this, new ImageExFailedEventArgs(e));
        }
    }
}
