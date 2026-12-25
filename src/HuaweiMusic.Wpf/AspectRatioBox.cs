using System.Windows;
using System.Windows.Controls;

namespace HuaweiMusic.Wpf;

public sealed class AspectRatioBox : Decorator
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(AspectRatioBox),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var width = double.IsInfinity(constraint.Width) || constraint.Width <= 0
            ? Child?.DesiredSize.Width ?? 0
            : constraint.Width;
        var height = HeightOf(width);
        Child?.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var height = HeightOf(arrangeSize.Width);
        Child?.Arrange(new Rect(0, 0, arrangeSize.Width, height));
        return new Size(arrangeSize.Width, height);
    }

    private double HeightOf(double width)
    {
        var ratio = Ratio;
        return ratio > 0 && width > 0 ? width / ratio : 0;
    }
}
