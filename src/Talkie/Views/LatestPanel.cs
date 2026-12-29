using System.Windows;
using System.Windows.Controls;

namespace Talkie.Views;

/// <summary>Stacks lines, the newest last. It is always complete; older ones that do not fit any more disappear as a whole.</summary>
public sealed class LatestPanel : Panel
{
    /// <summary>Where the stack stands: 0 at the top, 1 at the bottom.</summary>
    public static readonly DependencyProperty AnchorProperty = DependencyProperty.Register(nameof(Anchor), typeof(double), typeof(LatestPanel), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsArrange));
    public double Anchor { get => (double)GetValue(AnchorProperty); set => SetValue(AnchorProperty, value); }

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
        var (first, used) = (InternalChildren.Count, 0.0);
        while (first > 0 && (first == InternalChildren.Count || used + InternalChildren[first - 1].DesiredSize.Height < final.Height + .5)) used += InternalChildren[--first].DesiredSize.Height;
        var top = (final.Height - used) * Anchor;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var (child, height) = (InternalChildren[i], InternalChildren[i].DesiredSize.Height);
            child.Arrange(new Rect(0, i < first ? -height - 10 : top, final.Width, height));
            if (i >= first) top += height;
        }
        return final;
    }
}
