using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HuaweiMusic.Wpf;

internal static class LyricScroll
{
    private static readonly DependencyProperty AnimatedVerticalOffsetProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedVerticalOffset",
            typeof(double),
            typeof(LyricScroll),
            new PropertyMetadata(0.0, OnAnimatedVerticalOffsetChanged));

    private static readonly DependencyProperty AnimationTokenProperty =
        DependencyProperty.RegisterAttached(
            "AnimationToken",
            typeof(int),
            typeof(LyricScroll),
            new PropertyMetadata(0));

    private static void OnAnimatedVerticalOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer scroller)
        {
            scroller.ScrollToVerticalOffset((double)e.NewValue);
        }
    }

    public static void CancelScroll(ListBox lines)
    {
        if (FindScrollViewer(lines) is not { } scroller)
        {
            return;
        }

        var token = (int)scroller.GetValue(AnimationTokenProperty) + 1;
        scroller.SetValue(AnimationTokenProperty, token);
        var current = scroller.VerticalOffset;
        scroller.BeginAnimation(AnimatedVerticalOffsetProperty, null);
        scroller.ScrollToVerticalOffset(current);
    }

    public static void AttachEdgePadding(ListBox lines, Func<bool>? shouldRecenter = null)
    {
        void Apply() => ApplyEdgePadding(lines, shouldRecenter);

        lines.Loaded += (_, _) =>
        {
            Apply();
            lines.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Apply);
        };
        lines.SizeChanged += (_, _) => Apply();
    }

    public static bool CenterRow(ListBox lines, int index, bool animate = true)
    {
        var scroller = FindScrollViewer(lines);
        if (scroller == null || scroller.ViewportHeight <= 0)
        {
            return false;
        }

        if (!EnsureEdgePadding(lines, scroller))
        {
            return false;
        }

        if (index < 0
            || lines.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container
            || container.ActualHeight <= 0)
        {
            return false;
        }

        var top = container.TranslatePoint(new Point(0, 0), lines).Y;
        if (double.IsNaN(top) || double.IsInfinity(top))
        {
            return false;
        }

        var target = scroller.VerticalOffset + top - ((scroller.ViewportHeight - container.ActualHeight) / 2);
        var max = Math.Max(0, scroller.ExtentHeight - scroller.ViewportHeight);
        if (target < -0.5 || target > max + 0.5)
        {
            return false;
        }

        var clamped = Math.Max(0, Math.Min(max, target));
        var from = scroller.VerticalOffset;
        var token = (int)scroller.GetValue(AnimationTokenProperty) + 1;
        scroller.SetValue(AnimationTokenProperty, token);

        if (!animate || Math.Abs(clamped - from) < 1.0)
        {
            scroller.BeginAnimation(AnimatedVerticalOffsetProperty, null);
            scroller.ScrollToVerticalOffset(clamped);
            return true;
        }

        var animation = new DoubleAnimation(from, clamped, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        animation.Completed += (_, _) =>
        {
            if ((int)scroller.GetValue(AnimationTokenProperty) != token)
            {
                return;
            }

            scroller.BeginAnimation(AnimatedVerticalOffsetProperty, null);
            scroller.ScrollToVerticalOffset(clamped);
        };
        scroller.BeginAnimation(AnimatedVerticalOffsetProperty, animation, HandoffBehavior.SnapshotAndReplace);
        return true;
    }

    private static void ApplyEdgePadding(ListBox lines, Func<bool>? shouldRecenter)
    {
        var scroller = FindScrollViewer(lines);
        if (scroller == null || scroller.ViewportHeight <= 0)
        {
            return;
        }

        if (EnsureEdgePadding(lines, scroller))
        {
            return;
        }

        lines.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            lines.UpdateLayout();
            if (lines.SelectedIndex >= 0 && (shouldRecenter?.Invoke() ?? true))
            {
                CenterRow(lines, lines.SelectedIndex, animate: false);
            }
        });
    }

    private static bool EnsureEdgePadding(ListBox lines, ScrollViewer scroller)
    {
        if (FindItemsPanel(lines) is not { } panel)
        {
            return false;
        }

        var pad = scroller.ViewportHeight / 2;
        var margin = panel.Margin;
        if (Math.Abs(margin.Top - pad) < 0.5 && Math.Abs(margin.Bottom - pad) < 0.5)
        {
            return true;
        }

        panel.Margin = new Thickness(margin.Left, pad, margin.Right, pad);
        return false;
    }

    private static Panel? FindItemsPanel(DependencyObject root)
    {
        if (root is ItemsPresenter presenter)
        {
            var childCount = VisualTreeHelper.GetChildrenCount(presenter);
            for (var index = 0; index < childCount; index++)
            {
                if (VisualTreeHelper.GetChild(presenter, index) is Panel panel)
                {
                    return panel;
                }
            }

            return null;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            if (FindItemsPanel(VisualTreeHelper.GetChild(root, index)) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, index)) is { } result)
            {
                return result;
            }
        }

        return null;
    }
}
