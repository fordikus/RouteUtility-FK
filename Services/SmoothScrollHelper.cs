using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ZapretFK.Services;

/// <summary>
/// Frame-rate independent smooth mouse-wheel scroller using CompositionTarget.Rendering
/// exponential interpolation with instant direction-reversal pivoting and timestamp deduplication.
/// Precision touchpad pixel events pass through natively.
/// </summary>
public static class SmoothScrollHelper
{
    private sealed class WheelState
    {
        public bool Attached;
        public bool IsAnimating;
        public double TargetY;
        public double CurrentY;
        public double TargetX;
        public double CurrentX;
        public double LastAppliedY;
        public double LastAppliedX;
        public ulong LastEventTimestamp;
        public long LastTick;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, WheelState> States = new();

    public static void AttachDescendant(DependencyObject root, double pixelsPerNotch = 68.0)
    {
        if (root == null)
        {
            return;
        }

        ScrollViewer? sv = FindDescendant<ScrollViewer>(root);
        if (sv != null)
        {
            Attach(sv, pixelsPerNotch);
            return;
        }

        if (root is FrameworkElement fe)
        {
            void OnLoaded(object s, RoutedEventArgs e)
            {
                fe.Loaded -= OnLoaded;
                ScrollViewer? loadedSv = FindDescendant<ScrollViewer>(fe);
                if (loadedSv != null)
                {
                    Attach(loadedSv, pixelsPerNotch);
                }
            }
            fe.Loaded += OnLoaded;
        }
    }

    public static void AttachComboBox(ComboBox comboBox, double pixelsPerNotch = 64.0)
    {
        if (comboBox == null)
        {
            return;
        }

        comboBox.DropDownOpened += (s, _) =>
        {
            if (comboBox.XamlRoot == null)
            {
                return;
            }

            comboBox.DispatcherQueue?.TryEnqueue(() =>
            {
                foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(comboBox.XamlRoot))
                {
                    if (popup.Child == null)
                    {
                        continue;
                    }

                    ScrollViewer? sv = FindDescendant<ScrollViewer>(popup.Child);
                    if (sv != null)
                    {
                        Attach(sv, pixelsPerNotch);
                    }
                }
            });
        };
    }

    public static void Attach(ScrollViewer sv, double pixelsPerNotch = 68.0, UIElement? extraWheelSource = null)
    {
        if (sv == null)
        {
            return;
        }

        WheelState state = States.GetOrCreateValue(sv);
        if (extraWheelSource != null)
        {
            extraWheelSource.AddHandler(
                UIElement.PointerWheelChangedEvent,
                new PointerEventHandler((_, e) => OnPointerWheelChanged(sv, state, e, pixelsPerNotch)),
                handledEventsToo: true);
        }

        if (state.Attached)
        {
            return;
        }
        state.Attached = true;

        void AttachTarget(UIElement targetElement)
        {
            targetElement.AddHandler(
                UIElement.PointerWheelChangedEvent,
                new PointerEventHandler((_, e) => OnPointerWheelChanged(sv, state, e, pixelsPerNotch)),
                handledEventsToo: true);
        }

        void EnsureContentPresenterHooked()
        {
            UIElement? innerHook = FindDescendant<ScrollContentPresenter>(sv) as UIElement
                ?? (VisualTreeHelper.GetChildrenCount(sv) > 0 ? VisualTreeHelper.GetChild(sv, 0) as UIElement : null);

            AttachTarget(innerHook ?? sv);
        }

        if (VisualTreeHelper.GetChildrenCount(sv) > 0)
        {
            EnsureContentPresenterHooked();
        }
        else
        {
            void OnSvLoaded(object s, RoutedEventArgs e)
            {
                sv.Loaded -= OnSvLoaded;
                EnsureContentPresenterHooked();
            }
            sv.Loaded += OnSvLoaded;
        }

        sv.Unloaded += (_, _) => state.IsAnimating = false;
    }

    private static void OnPointerWheelChanged(ScrollViewer sv, WheelState state, PointerRoutedEventArgs e, double pixelsPerNotch)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(sv);
        if (point.Timestamp == state.LastEventTimestamp)
        {
            e.Handled = true;
            return;
        }

        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        bool horizontal = point.Properties.IsHorizontalMouseWheel ||
                          (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;

        if (horizontal)
        {
            if (sv.ScrollableWidth <= 0.5)
            {
                return;
            }

            state.LastEventTimestamp = point.Timestamp;
            e.Handled = true;

            double step = -(delta / 120.0) * pixelsPerNotch;
            if (!App.MainViewModel.HardwareAcceleration)
            {
                state.IsAnimating = false;
                sv.ChangeView(Math.Clamp(sv.HorizontalOffset + step, 0.0, sv.ScrollableWidth), null, null, disableAnimation: true);
                return;
            }

            SyncOrPivotHorizontal(sv, state, step);
            state.TargetX = Math.Clamp(state.TargetX + step, 0.0, sv.ScrollableWidth);
            StartAnimation(sv, state);
        }
        else
        {
            if (sv.ScrollableHeight <= 0.5)
            {
                return;
            }

            state.LastEventTimestamp = point.Timestamp;
            e.Handled = true;

            double step = -(delta / 120.0) * pixelsPerNotch;
            if (!App.MainViewModel.HardwareAcceleration)
            {
                state.IsAnimating = false;
                sv.ChangeView(null, Math.Clamp(sv.VerticalOffset + step, 0.0, sv.ScrollableHeight), null, disableAnimation: true);
                return;
            }

            SyncOrPivotVertical(sv, state, step);
            state.TargetY = Math.Clamp(state.TargetY + step, 0.0, sv.ScrollableHeight);
            StartAnimation(sv, state);
        }
    }

    private static void SyncOrPivotVertical(ScrollViewer sv, WheelState state, double step)
    {
        if (!state.IsAnimating)
        {
            state.CurrentY = sv.VerticalOffset;
            state.TargetY = sv.VerticalOffset;
            state.CurrentX = sv.HorizontalOffset;
            state.TargetX = sv.HorizontalOffset;
        }
        else if (Math.Sign(step) != 0 && Math.Sign(step) != Math.Sign(state.TargetY - state.CurrentY))
        {
            state.TargetY = state.CurrentY;
        }
    }

    private static void SyncOrPivotHorizontal(ScrollViewer sv, WheelState state, double step)
    {
        if (!state.IsAnimating)
        {
            state.CurrentX = sv.HorizontalOffset;
            state.TargetX = sv.HorizontalOffset;
            state.CurrentY = sv.VerticalOffset;
            state.TargetY = sv.VerticalOffset;
        }
        else if (Math.Sign(step) != 0 && Math.Sign(step) != Math.Sign(state.TargetX - state.CurrentX))
        {
            state.TargetX = state.CurrentX;
        }
    }

    private static void StartAnimation(ScrollViewer sv, WheelState state)
    {
        if (state.IsAnimating)
        {
            return;
        }

        state.IsAnimating = true;
        state.LastTick = System.Diagnostics.Stopwatch.GetTimestamp();

        void OnRendering(object? sender, object args)
        {
            if (!state.IsAnimating || !sv.IsLoaded)
            {
                CompositionTarget.Rendering -= OnRendering;
                state.IsAnimating = false;
                return;
            }

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = Math.Clamp((now - state.LastTick) / (double)System.Diagnostics.Stopwatch.Frequency, 0.004, 0.032);
            state.LastTick = now;

            state.TargetY = Math.Clamp(state.TargetY, 0.0, sv.ScrollableHeight);
            state.TargetX = Math.Clamp(state.TargetX, 0.0, sv.ScrollableWidth);

            double dy = state.TargetY - state.CurrentY;
            double dx = state.TargetX - state.CurrentX;

            if (Math.Abs(dy) < 0.20 && Math.Abs(dx) < 0.20)
            {
                state.CurrentY = state.TargetY;
                state.CurrentX = state.TargetX;
                state.LastAppliedY = state.TargetY;
                state.LastAppliedX = state.TargetX;
                sv.ChangeView(
                    sv.ScrollableWidth > 0 ? state.TargetX : null,
                    sv.ScrollableHeight > 0 ? state.TargetY : null,
                    null,
                    disableAnimation: true);
                CompositionTarget.Rendering -= OnRendering;
                state.IsAnimating = false;
                return;
            }

            double factor = 1.0 - Math.Exp(-11.0 * dt);
            state.CurrentY += dy * factor;
            state.CurrentX += dx * factor;
            state.LastAppliedY = state.CurrentY;
            state.LastAppliedX = state.CurrentX;

            sv.ChangeView(
                sv.ScrollableWidth > 0 ? state.CurrentX : null,
                sv.ScrollableHeight > 0 ? state.CurrentY : null,
                null,
                disableAnimation: true);
        }

        CompositionTarget.Rendering += OnRendering;
    }

    public static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            DependencyObject current = queue.Dequeue();
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(current, i);
                if (child is T match)
                {
                    return match;
                }
                queue.Enqueue(child);
            }
        }

        return null;
    }
}
