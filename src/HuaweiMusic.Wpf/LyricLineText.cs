using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class LyricLineText : FrameworkElement
{
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnLayoutPropertyChanged));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnLayoutPropertyChanged));

    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnLayoutPropertyChanged));

    public static readonly DependencyProperty FontStyleProperty = TextElement.FontStyleProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(FontStyles.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnLayoutPropertyChanged));

    public static readonly DependencyProperty FontStretchProperty = TextElement.FontStretchProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(FontStretches.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnBrushChanged));

    public static readonly DependencyProperty TextAlignmentProperty = TextBlock.TextAlignmentProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(TextAlignment.Left, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutPropertyChanged));

    public static readonly DependencyProperty TextWrappingProperty = TextBlock.TextWrappingProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(TextWrapping.NoWrap, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutPropertyChanged));

    public static readonly DependencyProperty TextTrimmingProperty = TextBlock.TextTrimmingProperty.AddOwner(
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(TextTrimming.None, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutPropertyChanged));

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IReadOnlyList<LyricSegment>),
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnSegmentsChanged));

    public static readonly DependencyProperty ProgressMsProperty = DependencyProperty.Register(
        nameof(ProgressMs),
        typeof(double),
        typeof(LyricLineText),
        new PropertyMetadata(-1d, OnProgressChanged));

    public static readonly DependencyProperty LineEndMsProperty = DependencyProperty.Register(
        nameof(LineEndMs),
        typeof(double?),
        typeof(LyricLineText),
        new PropertyMetadata(null, OnProgressChanged));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active),
        typeof(bool),
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SungBrushProperty = DependencyProperty.Register(
        nameof(SungBrush),
        typeof(Brush),
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    public static readonly DependencyProperty UnsungBrushProperty = DependencyProperty.Register(
        nameof(UnsungBrush),
        typeof(Brush),
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    public static readonly DependencyProperty IdleBrushProperty = DependencyProperty.Register(
        nameof(IdleBrush),
        typeof(Brush),
        typeof(LyricLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    private string _text = string.Empty;
    private double _cachedWidth = -1;
    private double _cachedDpi = -1;
    private FormattedText? _unsungFormatted;
    private FormattedText? _sungFormatted;
    private FormattedText? _idleFormatted;
    private Rect[]? _charRects;
    private List<Rect>? _visualLines;

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public FontStyle FontStyle
    {
        get => (FontStyle)GetValue(FontStyleProperty);
        set => SetValue(FontStyleProperty, value);
    }

    public FontStretch FontStretch
    {
        get => (FontStretch)GetValue(FontStretchProperty);
        set => SetValue(FontStretchProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => (TextAlignment)GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => (TextWrapping)GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public TextTrimming TextTrimming
    {
        get => (TextTrimming)GetValue(TextTrimmingProperty);
        set => SetValue(TextTrimmingProperty, value);
    }

    public IReadOnlyList<LyricSegment>? Segments
    {
        get => (IReadOnlyList<LyricSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public double ProgressMs
    {
        get => (double)GetValue(ProgressMsProperty);
        set => SetValue(ProgressMsProperty, value);
    }

    public double? LineEndMs
    {
        get => (double?)GetValue(LineEndMsProperty);
        set => SetValue(LineEndMsProperty, value);
    }

    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    public Brush? SungBrush
    {
        get => (Brush?)GetValue(SungBrushProperty);
        set => SetValue(SungBrushProperty, value);
    }

    public Brush? UnsungBrush
    {
        get => (Brush?)GetValue(UnsungBrushProperty);
        set => SetValue(UnsungBrushProperty, value);
    }

    public Brush? IdleBrush
    {
        get => (Brush?)GetValue(IdleBrushProperty);
        set => SetValue(IdleBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (string.IsNullOrEmpty(_text))
        {
            return new Size(0, 0);
        }

        var maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? 0
            : availableSize.Width;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = CreateFormattedText(_text, IdleBrush ?? Foreground, maxWidth, dpi);
        var width = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 1;
        if (!double.IsInfinity(availableSize.Width))
        {
            width = Math.Min(availableSize.Width, width);
        }

        return new Size(Math.Max(0, width), Math.Ceiling(ft.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        EnsureRenderCache(finalSize.Width);
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (string.IsNullOrEmpty(_text))
        {
            return;
        }

        EnsureRenderCache(ActualWidth);
        if (_idleFormatted == null || _unsungFormatted == null || _sungFormatted == null)
        {
            return;
        }

        var origin = new Point(0, 0);
        if (!Active)
        {
            drawingContext.DrawText(_idleFormatted, origin);
            return;
        }

        drawingContext.DrawText(_unsungFormatted, origin);

        var sweep = LyricsParser.ComputeSweepProgress(Segments, ProgressMs, LineEndMs);
        if (sweep.CompletedChars <= 0 && (sweep.ActiveCharLength <= 0 || sweep.ActiveFraction <= 0))
        {
            return;
        }

        if (sweep.CompletedChars >= _text.Length)
        {
            drawingContext.DrawText(_sungFormatted, origin);
            return;
        }

        var clip = BuildSweepClip(sweep);
        if (clip == null)
        {
            return;
        }

        drawingContext.PushClip(clip);
        drawingContext.DrawText(_sungFormatted, origin);
        drawingContext.Pop();
    }

    private Geometry? BuildSweepClip(LyricSweepProgress sweep)
    {
        if (_charRects == null || _charRects.Length == 0 || _visualLines == null || _visualLines.Count == 0)
        {
            return null;
        }

        Rect frontierRect = Rect.Empty;
        double frontierX = 0;

        if (sweep.ActiveCharLength > 0 && sweep.ActiveFraction > 0)
        {
            var start = Math.Clamp(sweep.ActiveCharStart, 0, _charRects.Length);
            var end = Math.Clamp(start + sweep.ActiveCharLength, start, _charRects.Length);
            double totalWidth = 0;
            for (var i = start; i < end; i++)
            {
                if (!_charRects[i].IsEmpty)
                {
                    totalWidth += _charRects[i].Width;
                }
            }

            if (totalWidth > 0)
            {
                var target = totalWidth * sweep.ActiveFraction;
                double accum = 0;
                for (var i = start; i < end; i++)
                {
                    var rect = _charRects[i];
                    if (rect.IsEmpty)
                    {
                        continue;
                    }

                    if (accum + rect.Width >= target || i == end - 1)
                    {
                        frontierRect = rect;
                        frontierX = rect.Left + Math.Clamp(target - accum, 0, rect.Width);
                        break;
                    }

                    accum += rect.Width;
                }
            }
        }

        if (frontierRect.IsEmpty && sweep.CompletedChars > 0)
        {
            var lastIdx = Math.Min(sweep.CompletedChars, _charRects.Length) - 1;
            for (var i = lastIdx; i >= 0; i--)
            {
                if (!_charRects[i].IsEmpty)
                {
                    frontierRect = _charRects[i];
                    frontierX = frontierRect.Right;
                    break;
                }
            }
        }

        if (frontierRect.IsEmpty)
        {
            return null;
        }

        var clipWidth = Math.Max(0, ActualWidth);
        if (_visualLines.Count == 1)
        {
            if (frontierX <= 0)
            {
                return null;
            }

            return new RectangleGeometry(new Rect(0, frontierRect.Top - 2, frontierX, frontierRect.Height + 4));
        }

        var group = new GeometryGroup();
        foreach (var line in _visualLines)
        {
            if (line.Bottom <= frontierRect.Top + 1)
            {
                group.Children.Add(new RectangleGeometry(new Rect(0, line.Top - 2, clipWidth, line.Height + 4)));
            }
            else if (line.Top <= frontierRect.Bottom - 1)
            {
                if (frontierX > 0)
                {
                    group.Children.Add(new RectangleGeometry(new Rect(0, line.Top - 2, frontierX, line.Height + 4)));
                }
            }
        }

        return group.Children.Count > 0 ? group : null;
    }

    private void EnsureRenderCache(double width)
    {
        if (string.IsNullOrEmpty(_text))
        {
            ClearCache();
            return;
        }

        var effectiveWidth = double.IsFinite(width) && width > 0 ? width : 0;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_unsungFormatted != null
            && Math.Abs(_cachedWidth - effectiveWidth) < 0.25
            && Math.Abs(_cachedDpi - dpi) < 0.001)
        {
            return;
        }

        _cachedWidth = effectiveWidth;
        _cachedDpi = dpi;

        var idle = IdleBrush ?? Foreground;
        var sung = SungBrush ?? idle;
        var unsung = UnsungBrush ?? idle;

        _idleFormatted = CreateFormattedText(_text, idle, effectiveWidth, dpi);
        _unsungFormatted = CreateFormattedText(_text, unsung, effectiveWidth, dpi);
        _sungFormatted = CreateFormattedText(_text, sung, effectiveWidth, dpi);

        var rects = new Rect[_text.Length];
        var lines = new List<Rect>();
        var origin = new Point(0, 0);
        for (var i = 0; i < _text.Length; i++)
        {
            var geo = _unsungFormatted.BuildHighlightGeometry(origin, i, 1);
            var bounds = geo != null ? geo.Bounds : Rect.Empty;
            if (bounds.IsEmpty || double.IsNaN(bounds.Width) || bounds.Width < 0 || bounds.Height <= 0)
            {
                rects[i] = Rect.Empty;
                continue;
            }

            rects[i] = bounds;
            var merged = false;
            for (var li = 0; li < lines.Count; li++)
            {
                var existing = lines[li];
                var overlap = Math.Min(existing.Bottom, bounds.Bottom) - Math.Max(existing.Top, bounds.Top);
                if (overlap > Math.Min(existing.Height, bounds.Height) * 0.4)
                {
                    lines[li] = Rect.Union(existing, bounds);
                    merged = true;
                    break;
                }
            }

            if (!merged)
            {
                lines.Add(bounds);
            }
        }

        lines.Sort((a, b) => a.Top.CompareTo(b.Top));
        _charRects = rects;
        _visualLines = lines;
    }

    private FormattedText CreateFormattedText(string text, Brush brush, double maxWidth, double dpi)
    {
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection,
            typeface,
            FontSize,
            brush,
            dpi)
        {
            TextAlignment = TextAlignment,
            MaxTextWidth = maxWidth > 0 ? maxWidth : 0,
        };

        if (TextWrapping == TextWrapping.NoWrap)
        {
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming;
        }
        else
        {
            ft.Trimming = TextTrimming.None;
        }

        return ft;
    }

    private void ClearCache()
    {
        _cachedWidth = -1;
        _cachedDpi = -1;
        _unsungFormatted = null;
        _sungFormatted = null;
        _idleFormatted = null;
        _charRects = null;
        _visualLines = null;
    }

    private void RefreshBrushes()
    {
        var idle = IdleBrush ?? Foreground;
        var sung = SungBrush ?? idle;
        var unsung = UnsungBrush ?? idle;
        _idleFormatted?.SetForegroundBrush(idle);
        _unsungFormatted?.SetForegroundBrush(unsung);
        _sungFormatted?.SetForegroundBrush(sung);
        InvalidateVisual();
    }

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (LyricLineText)d;
        var segments = control.Segments;
        if (segments == null || segments.Count == 0)
        {
            control._text = string.Empty;
        }
        else
        {
            var sb = new StringBuilder();
            foreach (var seg in segments)
            {
                sb.Append(seg.Text);
            }

            control._text = sb.ToString();
        }

        control.ClearCache();
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((LyricLineText)d).ClearCache();
    }

    private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((LyricLineText)d).RefreshBrushes();
    }

    private static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (LyricLineText)d;
        if (control.Active)
        {
            control.InvalidateVisual();
        }
    }
}
