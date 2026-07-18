using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using FluentAvalonia.UI.Controls;
using Microsoft.Toolkit.Uwp.UI.Controls;

namespace HyPlayer.Controls;

/// <summary>
/// UWP <c>Microsoft.UI.Xaml.Controls.PersonPicture</c> 的 Avalonia 兼容实现。
/// 圆形裁剪头像；内部复用 <see cref="ImageEx"/> 完成 URL 异步加载与磁盘/内存缓存；
/// <see cref="ProfilePicture"/> 为空或图片加载失败时显示人像图标回退。
/// 点击交互直接使用控件继承的 Tapped 等输入事件。
/// </summary>
[TemplatePart(Name = RootBorderPart, Type = typeof(Border))]
[TemplatePart(Name = ImagePart, Type = typeof(ImageEx))]
[TemplatePart(Name = FallbackIconPart, Type = typeof(FASymbolIcon))]
public partial class PersonPicture : TemplatedControl
{
    private const string RootBorderPart = "RootBorder";
    private const string ImagePart = "Image";
    private const string FallbackIconPart = "FallbackIcon";

    /// <summary>
    /// Identifies the <see cref="ProfilePicture"/> styled property.
    /// </summary>
    public static readonly StyledProperty<object> ProfilePictureProperty =
        AvaloniaProperty.Register<PersonPicture, object>(nameof(ProfilePicture));

    private Border _rootBorder;
    private ImageEx _image;
    private FASymbolIcon _fallbackIcon;

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(PersonPicture);

    /// <summary>
    /// Gets or sets the profile picture source.
    /// Accepts an Avalonia <see cref="Avalonia.Media.IImage"/>, a URL string, or a <see cref="Uri"/>,
    /// 与 <see cref="ImageEx.Source"/> 接受的类型一致。
    /// </summary>
    public object ProfilePicture
    {
        get => GetValue(ProfilePictureProperty);
        set => SetValue(ProfilePictureProperty, value);
    }

    /// <inheritdoc/>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_image != null)
        {
            _image.ImageExOpened -= OnImageExOpened;
            _image.ImageExFailed -= OnImageExFailed;
        }

        _rootBorder = e.NameScope.Find<Border>(RootBorderPart);
        _image = e.NameScope.Find<ImageEx>(ImagePart);
        _fallbackIcon = e.NameScope.Find<FASymbolIcon>(FallbackIconPart);

        if (_image != null)
        {
            _image.ImageExOpened += OnImageExOpened;
            _image.ImageExFailed += OnImageExFailed;
        }

        UpdateFallbackVisibility(IsEmptySource(ProfilePicture));
        UpdateCircleClip();
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ProfilePictureProperty)
        {
            UpdateFallbackVisibility(IsEmptySource(change.GetNewValue<object>()));
        }
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateCircleClip();
    }

    private void OnImageExOpened(object sender, ImageExOpenedEventArgs e)
    {
        UpdateFallbackVisibility(false);
    }

    private void OnImageExFailed(object sender, ImageExFailedEventArgs e)
    {
        UpdateFallbackVisibility(true);
    }

    private static bool IsEmptySource(object source)
    {
        return source == null || source is string s && string.IsNullOrWhiteSpace(s);
    }

    private void UpdateFallbackVisibility(bool showFallback)
    {
        if (_fallbackIcon != null)
        {
            _fallbackIcon.IsVisible = showFallback;
        }

        if (_image != null)
        {
            _image.IsVisible = !showFallback;
        }
    }

    private void UpdateCircleClip()
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (double.IsNaN(size) || size <= 0)
        {
            return;
        }

        if (_rootBorder != null)
        {
            _rootBorder.CornerRadius = new CornerRadius(size / 2);
        }

        if (_fallbackIcon != null)
        {
            _fallbackIcon.FontSize = size / 2;
        }
    }
}
