// Copyright (c) Microsoft Corporation. All rights reserved. Licensed under the MIT License.
// 移植自 WinUI microsoft-ui-xaml controls/dev/PersonPicture/PersonPicture.cpp（Avalonia 版）。
//
// 与 WinUI 版的已知差异（PORT-TODO，Stage 1）：
// - Contact 属性未移植：依赖 Windows.ApplicationModel.Contacts，HyPlayer 未使用。
//   PreferSmallImage 仅影响 Contact 头像选取，保留属性但当前无效。
// - ProfilePicture 类型为 object（接受 IImage / URL 字符串 / Uri，交给内部 ImageEx 处理），
//   WinUI 中为 ImageSource。
// - 照片渲染复用 ImageEx（URL 异步加载与缓存），替代 WinUI 的 ImageBrush 填充椭圆；
//   图片加载失败时按 HyPlayer 需求回退到 Initials/NoPhotoOrInitials 状态（WinUI 原行为是显示空白照片）。
// - UpdateAutomationName / PersonPictureAutomationPeer 未移植（无障碍自动化名称与徽章复数本地化）。
// - 视觉状态（Photo/Initials/NoPhotoOrInitials/Group 与 BadgeStates）由伪类承载，Avalonia 没有 VisualStateManager。

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using Microsoft.Toolkit.Uwp.UI.Controls;

namespace HyPlayer.UI.Controls;

/// <summary>
/// WinUI <c>Microsoft.UI.Xaml.Controls.PersonPicture</c> 的 Avalonia 移植。
/// 圆形裁剪头像；无照片时依次回退为首字母、人像图标；IsGroup 时显示多人图标。
/// 点击交互直接使用控件继承的 Tapped 等输入事件。
/// </summary>
[TemplatePart(Name = InitialsTextBlockPart, Type = typeof(TextBlock))]
[TemplatePart(Name = ImagePart, Type = typeof(ImageEx))]
[TemplatePart(Name = PlaceholderPersonIconPart, Type = typeof(FASymbolIcon))]
[TemplatePart(Name = PlaceholderGroupIconPart, Type = typeof(FASymbolIcon))]
[TemplatePart(Name = BadgeNumberTextBlockPart, Type = typeof(TextBlock))]
[TemplatePart(Name = BadgeGlyphIconPart, Type = typeof(FAFontIcon))]
[TemplatePart(Name = BadgingEllipsePart, Type = typeof(Ellipse))]
[TemplatePart(Name = BadgingBackgroundEllipsePart, Type = typeof(Ellipse))]
public partial class PersonPicture : TemplatedControl
{
    private const string InitialsTextBlockPart = "InitialsTextBlock";
    private const string ImagePart = "Image";
    private const string PlaceholderPersonIconPart = "PlaceholderPersonIcon";
    private const string PlaceholderGroupIconPart = "PlaceholderGroupIcon";
    private const string BadgeNumberTextBlockPart = "BadgeNumberTextBlock";
    private const string BadgeGlyphIconPart = "BadgeGlyphIcon";
    private const string BadgingEllipsePart = "BadgingEllipse";
    private const string BadgingBackgroundEllipsePart = "BadgingBackgroundEllipse";

    // CommonStates（WinUI 视觉状态 Photo / Initials / NoPhotoOrInitials / Group）
    private const string PhotoState = ":photo";
    private const string InitialsState = ":initials";
    private const string NoPhotoOrInitialsState = ":nophoto";
    private const string GroupState = ":group";

    // BadgeStates（WinUI 视觉状态 NoBadge / BadgeWithoutImageSource / BadgeWithImageSource）
    private const string NoBadgeState = ":nobadge";
    private const string BadgeWithoutImageSourceState = ":badgewithoutimage";
    private const string BadgeWithImageSourceState = ":badgewithimage";

    /// <summary>
    /// Identifies the <see cref="BadgeNumber"/> styled property.
    /// </summary>
    public static readonly StyledProperty<int> BadgeNumberProperty =
        AvaloniaProperty.Register<PersonPicture, int>(nameof(BadgeNumber));

    /// <summary>
    /// Identifies the <see cref="BadgeGlyph"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> BadgeGlyphProperty =
        AvaloniaProperty.Register<PersonPicture, string>(nameof(BadgeGlyph), string.Empty);

    /// <summary>
    /// Identifies the <see cref="BadgeImageSource"/> styled property.
    /// </summary>
    public static readonly StyledProperty<IImageBrushSource> BadgeImageSourceProperty =
        AvaloniaProperty.Register<PersonPicture, IImageBrushSource>(nameof(BadgeImageSource));

    /// <summary>
    /// Identifies the <see cref="BadgeText"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> BadgeTextProperty =
        AvaloniaProperty.Register<PersonPicture, string>(nameof(BadgeText), string.Empty);

    /// <summary>
    /// Identifies the <see cref="IsGroup"/> styled property.
    /// </summary>
    public static readonly StyledProperty<bool> IsGroupProperty =
        AvaloniaProperty.Register<PersonPicture, bool>(nameof(IsGroup));

    /// <summary>
    /// Identifies the <see cref="DisplayName"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> DisplayNameProperty =
        AvaloniaProperty.Register<PersonPicture, string>(nameof(DisplayName), string.Empty);

    /// <summary>
    /// Identifies the <see cref="Initials"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> InitialsProperty =
        AvaloniaProperty.Register<PersonPicture, string>(nameof(Initials), string.Empty);

    /// <summary>
    /// Identifies the <see cref="PreferSmallImage"/> styled property.
    /// </summary>
    public static readonly StyledProperty<bool> PreferSmallImageProperty =
        AvaloniaProperty.Register<PersonPicture, bool>(nameof(PreferSmallImage));

    /// <summary>
    /// Identifies the <see cref="ProfilePicture"/> styled property.
    /// </summary>
    public static readonly StyledProperty<object> ProfilePictureProperty =
        AvaloniaProperty.Register<PersonPicture, object>(nameof(ProfilePicture));

    /// <summary>
    /// Identifies the <see cref="TemplateSettings"/> direct property.
    /// </summary>
    public static readonly DirectProperty<PersonPicture, PersonPictureTemplateSettings> TemplateSettingsProperty =
        AvaloniaProperty.RegisterDirect<PersonPicture, PersonPictureTemplateSettings>(
            nameof(TemplateSettings), o => o.TemplateSettings);

    private string _commonState;
    private string _badgeState;

    private TextBlock _initialsTextBlock;
    private ImageEx _image;
    private FASymbolIcon _placeholderPersonIcon;
    private FASymbolIcon _placeholderGroupIcon;
    private TextBlock _badgeNumberTextBlock;
    private FAFontIcon _badgeGlyphIcon;
    private Ellipse _badgingEllipse;
    private Ellipse _badgingBackgroundEllipse;

    /// <summary>
    /// The initials from the DisplayName property.
    /// </summary>
    private string _displayNameInitials = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersonPicture"/> class.
    /// </summary>
    public PersonPicture()
    {
        TemplateSettings = new PersonPictureTemplateSettings();
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(PersonPicture);

    /// <summary>
    /// Gets the template settings containing calculated values for use in the control's template.
    /// </summary>
    public PersonPictureTemplateSettings TemplateSettings { get; }

    /// <summary>
    /// Gets or sets the badge number. 0 表示不显示。
    /// </summary>
    public int BadgeNumber
    {
        get => GetValue(BadgeNumberProperty);
        set => SetValue(BadgeNumberProperty, value);
    }

    /// <summary>
    /// Gets or sets the badge glyph (符号字体字符)。
    /// </summary>
    public string BadgeGlyph
    {
        get => GetValue(BadgeGlyphProperty);
        set => SetValue(BadgeGlyphProperty, value);
    }

    /// <summary>
    /// Gets or sets the badge image source.
    /// WinUI 中为 ImageSource；Avalonia 12 画刷源类型为 <see cref="IImageBrushSource"/>（Bitmap 同时实现两者）。
    /// </summary>
    public IImageBrushSource BadgeImageSource
    {
        get => GetValue(BadgeImageSourceProperty);
        set => SetValue(BadgeImageSourceProperty, value);
    }

    /// <summary>
    /// Gets or sets the badge text.
    /// </summary>
    /// <remarks>
    /// PORT-TODO (Stage 1): WinUI 中该属性仅用于无障碍 AutomationName；
    /// 自动化名称尚未移植，当前设置此属性没有效果。
    /// </remarks>
    public string BadgeText
    {
        get => GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the control displays a group of people.
    /// </summary>
    public bool IsGroup
    {
        get => GetValue(IsGroupProperty);
        set => SetValue(IsGroupProperty, value);
    }

    /// <summary>
    /// Gets or sets the display name used to generate initials when no <see cref="ProfilePicture"/> is set.
    /// </summary>
    public string DisplayName
    {
        get => GetValue(DisplayNameProperty);
        set => SetValue(DisplayNameProperty, value);
    }

    /// <summary>
    /// Gets or sets the initials displayed when no <see cref="ProfilePicture"/> is set.
    /// </summary>
    public string Initials
    {
        get => GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether a small contact image is preferred.
    /// </summary>
    /// <remarks>
    /// PORT-TODO (Stage 1): 仅影响 Contact 头像选取；Contact 未移植，当前设置此属性没有效果。
    /// </remarks>
    public bool PreferSmallImage
    {
        get => GetValue(PreferSmallImageProperty);
        set => SetValue(PreferSmallImageProperty, value);
    }

    /// <summary>
    /// Gets or sets the profile picture source.
    /// 接受 <see cref="IImage"/>、URL 字符串或 <see cref="Uri"/>，与 ImageEx.Source 一致。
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

        // Retrieve pointers to stable controls
        _initialsTextBlock = e.NameScope.Find<TextBlock>(InitialsTextBlockPart);
        _image = e.NameScope.Find<ImageEx>(ImagePart);
        _placeholderPersonIcon = e.NameScope.Find<FASymbolIcon>(PlaceholderPersonIconPart);
        _placeholderGroupIcon = e.NameScope.Find<FASymbolIcon>(PlaceholderGroupIconPart);
        _badgeNumberTextBlock = e.NameScope.Find<TextBlock>(BadgeNumberTextBlockPart);
        _badgeGlyphIcon = e.NameScope.Find<FAFontIcon>(BadgeGlyphIconPart);
        _badgingEllipse = e.NameScope.Find<Ellipse>(BadgingEllipsePart);
        _badgingBackgroundEllipse = e.NameScope.Find<Ellipse>(BadgingBackgroundEllipsePart);

        if (_image != null)
        {
            _image.ImageExOpened += OnImageExOpened;
            _image.ImageExFailed += OnImageExFailed;
        }

        UpdateBadge();
        UpdateIfReady();
        UpdateLayoutMetrics();
    }

    /// <summary>
    /// Property changed handler，与 WinUI OnPropertyChanged 的路由一致。
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        var property = change.Property;

        if (property == BadgeNumberProperty ||
            property == BadgeGlyphProperty ||
            property == BadgeImageSourceProperty)
        {
            UpdateBadge();
        }
        else if (property == BadgeTextProperty)
        {
            // PORT-TODO (Stage 1): WinUI 在此更新 AutomationName，自动化名称尚未移植。
        }
        else if (property == DisplayNameProperty)
        {
            OnDisplayNameChanged();
        }
        else if (property == ProfilePictureProperty ||
                 property == InitialsProperty ||
                 property == IsGroupProperty)
        {
            UpdateIfReady();
        }
        // No additional action required for PreferSmallImageProperty
    }

    /// <summary>
    /// Helper to determine the initials that should be shown.
    /// </summary>
    private string GetInitials()
    {
        if (!string.IsNullOrEmpty(Initials))
        {
            return Initials;
        }

        return _displayNameInitials;
    }

    /// <summary>
    /// Helper to determine the image source that should be shown.
    /// </summary>
    private object GetImageSource()
    {
        return IsEmptySource(ProfilePicture) ? null : ProfilePicture;
    }

    /// <summary>
    /// Updates Control elements, if available, with the latest values.
    /// </summary>
    private void UpdateIfReady()
    {
        var initials = GetInitials();
        var imageSrc = GetImageSource();

        TemplateSettings.ActualInitials = initials ?? string.Empty;

        // If the control is converted to 'Group-mode', we'll clear individual-specific information.
        // When IsGroup evaluates to false, we will restore state.
        if (IsGroup)
        {
            GoToCommonState(GroupState);
        }
        else if (imageSrc != null)
        {
            GoToCommonState(PhotoState);
        }
        else if (!string.IsNullOrEmpty(initials))
        {
            GoToCommonState(InitialsState);
        }
        else
        {
            GoToCommonState(NoPhotoOrInitialsState);
        }
    }

    /// <summary>
    /// Updates the state of the Badging element.
    /// </summary>
    private void UpdateBadge()
    {
        if (BadgeImageSource != null)
        {
            UpdateBadgeImageSource();
        }
        else if (BadgeNumber != 0)
        {
            UpdateBadgeNumber();
        }
        else if (!string.IsNullOrEmpty(BadgeGlyph))
        {
            UpdateBadgeGlyph();
        }
        // No badge properties set, so clear the badge XAML
        else
        {
            GoToBadgeState(NoBadgeState);

            if (_badgeNumberTextBlock != null)
            {
                _badgeNumberTextBlock.Text = string.Empty;
            }

            if (_badgeGlyphIcon != null)
            {
                _badgeGlyphIcon.Glyph = string.Empty;
            }
        }
    }

    /// <summary>
    /// Updates Badging Number text element.
    /// </summary>
    private void UpdateBadgeNumber()
    {
        if (_badgingEllipse == null || _badgeNumberTextBlock == null)
        {
            return;
        }

        var badgeNumber = BadgeNumber;

        if (badgeNumber <= 0)
        {
            GoToBadgeState(NoBadgeState);
            _badgeNumberTextBlock.Text = string.Empty;
            return;
        }

        // should have badging number to show if we are here
        GoToBadgeState(BadgeWithoutImageSourceState);

        _badgeNumberTextBlock.Text = badgeNumber <= 99
            ? badgeNumber.ToString()
            : "99+";
    }

    /// <summary>
    /// Updates Badging Glyph element.
    /// </summary>
    private void UpdateBadgeGlyph()
    {
        if (_badgingEllipse == null || _badgeGlyphIcon == null)
        {
            return;
        }

        var badgeGlyph = BadgeGlyph;

        if (string.IsNullOrEmpty(badgeGlyph))
        {
            GoToBadgeState(NoBadgeState);
            _badgeGlyphIcon.Glyph = string.Empty;
            return;
        }

        // should have badging Glyph to show if we are here
        GoToBadgeState(BadgeWithoutImageSourceState);

        _badgeGlyphIcon.Glyph = badgeGlyph;
    }

    /// <summary>
    /// Updates Badging Image element.
    /// </summary>
    private void UpdateBadgeImageSource()
    {
        if (_badgingEllipse == null)
        {
            return;
        }

        if (BadgeImageSource != null)
        {
            _badgingEllipse.Fill = new ImageBrush
            {
                Source = BadgeImageSource,
                Stretch = Stretch.UniformToFill
            };

            GoToBadgeState(BadgeWithImageSourceState);
        }
        else
        {
            _badgingEllipse.Fill = null;
            GoToBadgeState(NoBadgeState);
        }
    }

    private void OnDisplayNameChanged()
    {
        _displayNameInitials = InitialsGenerator.InitialsFromDisplayName(DisplayName ?? string.Empty);

        UpdateIfReady();
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        var widthChanged = e.NewSize.Width != e.PreviousSize.Width;
        var heightChanged = e.NewSize.Height != e.PreviousSize.Height;
        double newSize;

        if (widthChanged && heightChanged)
        {
            // Maintain circle by enforcing the new size on both Width and Height.
            // To do so, we will use the minimum value.
            newSize = Math.Min(e.NewSize.Width, e.NewSize.Height);
        }
        else if (widthChanged)
        {
            newSize = e.NewSize.Width;
        }
        else if (heightChanged)
        {
            newSize = e.NewSize.Height;
        }
        else
        {
            return;
        }

        if (!double.IsNaN(newSize) && newSize > 0 && (Width != newSize || Height != newSize))
        {
            Height = newSize;
            Width = newSize;
        }

        UpdateLayoutMetrics();
    }

    /// <summary>
    /// 按 WinUI 设计规格更新字号、徽章圆盘尺寸与照片圆形裁剪。
    /// </summary>
    private void UpdateLayoutMetrics()
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (double.IsNaN(size) || size <= 0)
        {
            return;
        }

        // Calculate the FontSize of the control's text. Design guidelines have specified the
        // font size to be 42% of the container. Since it's circular, 42% of either Width or Height.
        // Note that we cap it to a minimum of 1, since a font size of less than 1 is an invalid value
        // that will result in a failure.
        var fontSize = Math.Max(1.0, size * .42);

        if (_initialsTextBlock != null)
        {
            _initialsTextBlock.FontSize = fontSize;
        }

        if (_placeholderPersonIcon != null)
        {
            _placeholderPersonIcon.FontSize = fontSize;
        }

        if (_placeholderGroupIcon != null)
        {
            _placeholderGroupIcon.FontSize = fontSize;
        }

        // 照片区域沿用 ImageEx 的 CornerRadius 裁剪为圆形。
        if (_image != null)
        {
            _image.CornerRadius = new CornerRadius(size / 2);
        }

        if (_badgingEllipse != null &&
            _badgingBackgroundEllipse != null &&
            _badgeNumberTextBlock != null &&
            _badgeGlyphIcon != null)
        {
            // Maintain badging circle and font size by enforcing the new size on both Width and Height.
            // Design guidelines have specified the font size to be 60% of the badging plate, and we want to keep
            // badging plate to be about 50% of the control so that don't block the initial/profile picture.
            var badgeSize = size * 0.5;
            _badgingEllipse.Height = badgeSize;
            _badgingEllipse.Width = badgeSize;
            _badgingBackgroundEllipse.Height = badgeSize;
            _badgingBackgroundEllipse.Width = badgeSize;
            _badgeNumberTextBlock.FontSize = Math.Max(1.0, badgeSize * 0.6);
            _badgeGlyphIcon.FontSize = Math.Max(1.0, badgeSize * 0.6);
        }
    }

    private void OnImageExOpened(object sender, ImageExOpenedEventArgs e)
    {
        if (!IsGroup)
        {
            GoToCommonState(PhotoState);
        }
    }

    private void OnImageExFailed(object sender, ImageExFailedEventArgs e)
    {
        // HyPlayer 需求：图片加载失败时给出可见回退（WinUI 原行为是显示空白照片）。
        if (!IsGroup)
        {
            GoToCommonState(!string.IsNullOrEmpty(GetInitials()) ? InitialsState : NoPhotoOrInitialsState);
        }
    }

    private static bool IsEmptySource(object source)
    {
        return source == null || source is string s && string.IsNullOrWhiteSpace(s);
    }

    private void GoToCommonState(string state)
    {
        if (_commonState == state)
        {
            return;
        }

        if (_commonState != null)
        {
            PseudoClasses.Set(_commonState, false);
        }

        PseudoClasses.Set(state, true);
        _commonState = state;
    }

    private void GoToBadgeState(string state)
    {
        if (_badgeState == state)
        {
            return;
        }

        if (_badgeState != null)
        {
            PseudoClasses.Set(_badgeState, false);
        }

        PseudoClasses.Set(state, true);
        _badgeState = state;
    }
}
