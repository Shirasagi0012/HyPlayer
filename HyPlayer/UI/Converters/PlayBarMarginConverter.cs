using Avalonia;

namespace HyPlayer.UI.Converters;

public sealed class PlayBarMarginConverter : PlayBarValueConverter
{
    protected override object ExpandedValue => new Thickness(12);

    protected override object CompactValue => new Thickness(0);
}
