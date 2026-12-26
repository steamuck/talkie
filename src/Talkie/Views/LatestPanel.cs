using System.Windows;
using System.Windows.Controls;

namespace Talkie.Views;

/// <summary>Stacks lines from the bottom up. The newest is always complete; older ones that do not fit any more disappear as a whole.</summary>
public sealed class LatestPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(available.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }
        return new Size(width, Math.Min(height, available.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var top = final.Height; var full = false;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var child = InternalChildren[i]; var height = child.DesiredSize.Height;
            full |= i < InternalChildren.Count - 1 && height > top + .5;
            if (!full) top -= height;
            child.Arrange(new Rect(0, full ? -height - 10 : top, final.Width, height));
        }
        return final;
    }
}
