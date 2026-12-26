// Copyright (c) Microsoft Corporation. All rights reserved. Licensed under the MIT License.
// 移植自 WinUI microsoft-ui-xaml controls/dev/PersonPicture/PersonPictureTemplateSettings.h。

using Avalonia;

namespace HyPlayer.UI.Controls;

/// <summary>
/// WinUI <c>PersonPictureTemplateSettings</c> 的移植。
/// 为控件模板提供由 PersonPicture 计算后的值。
/// </summary>
/// <remarks>
/// WinUI 的 <c>ActualImageBrush</c> 未移植：本实现的照片渲染复用
/// Microsoft.Toolkit.Uwp.UI.Controls.ImageEx（URL 异步加载、缓存与失败回退），
/// 不通过 ImageBrush 填充椭圆；ImageBrush 也无法表达"正在下载的 URL"这一中间状态。
/// </remarks>
public class PersonPictureTemplateSettings : AvaloniaObject
{
    /// <summary>
    /// Identifies the <see cref="ActualInitials"/> styled property.
    /// </summary>
    public static readonly StyledProperty<string> ActualInitialsProperty =
        AvaloniaProperty.Register<PersonPictureTemplateSettings, string>(nameof(ActualInitials), string.Empty);

    /// <summary>
    /// Gets the initials actually displayed by the control
    /// (显式 Initials 优先，其次由 DisplayName 生成的首字母)。
    /// </summary>
    public string ActualInitials
    {
        get => GetValue(ActualInitialsProperty);
        internal set => SetValue(ActualInitialsProperty, value);
    }
}
