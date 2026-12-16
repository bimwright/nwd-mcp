#nullable disable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Bimwright.Nwd.Shared.Views
{
    /// <summary>Shared History and Reports window chrome: wrapped tips and eased scrolling.</summary>
    internal static class HistoryChrome
    {
        internal static ToolTip Tip(string text)
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 280 };
            var source = text ?? "";
            var index = 0;
            while (index < source.Length)
            {
                var open = source.IndexOf("**", index, StringComparison.Ordinal);
                if (open < 0)
                {
                    block.Inlines.Add(new Run(source.Substring(index)));
                    break;
                }
                if (open > index) block.Inlines.Add(new Run(source.Substring(index, open - index)));
                var close = source.IndexOf("**", open + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    block.Inlines.Add(new Run(source.Substring(open)));
                    break;
                }
                block.Inlines.Add(new Run(source.Substring(open + 2, close - open - 2)) { FontWeight = FontWeights.Bold });
                index = close + 2;
            }
            return new ToolTip { Content = block };
        }

        internal static void Guide(FrameworkElement element, string text)
        {
            if (element == null) return;
            element.ToolTip = Tip(text);
            ToolTipService.SetShowOnDisabled(element, true);
        }
        private static readonly DependencyProperty SmoothOffsetProperty = DependencyProperty.RegisterAttached(
            "SmoothOffset", typeof(double), typeof(HistoryChrome),
            new PropertyMetadata(0d, (d, e) => (d as ScrollViewer)?.ScrollToVerticalOffset((double)e.NewValue)));

        private static readonly DependencyProperty SmoothStateProperty = DependencyProperty.RegisterAttached(
            "SmoothState", typeof(WheelState), typeof(HistoryChrome), new PropertyMetadata(null));

        internal static void Wheel(ScrollViewer viewer, MouseWheelEventArgs e, double step)
        {
            if (viewer != null && !e.Handled && !SystemParameters.ClientAreaAnimation)
            {
                StopWheel(viewer);
                viewer.ScrollToVerticalOffset(Math.Max(0, Math.Min(viewer.ScrollableHeight, viewer.VerticalOffset - e.Delta * step)));
                e.Handled = true;
                return;
            }
            if (viewer == null || e == null || viewer.ScrollableHeight <= 0) return;
            e.Handled = true;
            var state = viewer.GetValue(SmoothStateProperty) as WheelState;
            if (state == null)
            {
                state = new WheelState();
                viewer.SetValue(SmoothStateProperty, state);
            }
            var current = viewer.VerticalOffset;
            if (!state.Wheeling) state.Target = current;
            state.Target = Math.Max(0, Math.Min(viewer.ScrollableHeight, state.Target - e.Delta * step));
            var distance = Math.Abs(state.Target - current);
            if (distance < 0.5) return;
            var token = ++state.Token;
            state.Wheeling = true;
            viewer.BeginAnimation(SmoothOffsetProperty, null);
            viewer.SetCurrentValue(SmoothOffsetProperty, current);
            var duration = step < 0.4
                ? Math.Min(460, 220 + distance * 0.55)
                : Math.Min(320, 140 + distance * 0.35);
            var animation = new DoubleAnimation(current, state.Target, TimeSpan.FromMilliseconds(duration))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            animation.Completed += (s, args) =>
            {
                if (token == state.Token) state.Wheeling = false;
            };
            viewer.BeginAnimation(SmoothOffsetProperty, animation);
        }

        /// <summary>Stop an eased wheel movement before focus navigation chooses a new reading position.</summary>
        internal static void StopWheel(ScrollViewer viewer)
        {
            if (!(viewer?.GetValue(SmoothStateProperty) is WheelState state)) return;
            var offset = viewer.VerticalOffset;
            state.Token++;
            state.Wheeling = false;
            state.Target = offset;
            viewer.BeginAnimation(SmoothOffsetProperty, null);
            viewer.SetCurrentValue(SmoothOffsetProperty, offset);
        }

        internal static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var viewer = child as ScrollViewer ?? FindScrollViewer(child);
                if (viewer != null) return viewer;
            }
            return null;
        }

        internal static Border FadeEdge(bool top)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(top ? (byte)96 : (byte)0, 255, 255, 255), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(top ? (byte)0 : (byte)96, 255, 255, 255), 1));
            brush.Freeze();
            return new Border
            {
                Height = 14,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                Opacity = 0,
                Background = brush
            };
        }

        internal static void FadeTo(UIElement fade, bool show)
        {
            if (fade == null) return;
            fade.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private sealed class WheelState
        {
            public double Target;
            public bool Wheeling;
            public int Token;
        }
    }
}
