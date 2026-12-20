// SPDX-License-Identifier: GPL-2.0-only
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NekoDrop;

/// Touch and wheel scrolling for every list and page of the client. WPF's
/// ScrollViewer ignores a finger drag unless PanningMode is set, jumps a whole
/// step per wheel notch, and lets the window bounce when a touch pan hits the
/// end. Registered once for the ScrollViewer class, so new windows get it too.
static class SmoothScroll
{
    // Pixels per unit of wheel delta: 120 (one notch) moves 40 px, a bit
    // less than WPF's 48, and precision touchpads send small deltas.
    const double PixelsPerDelta = 40.0 / 120.0;
    // Time constant of the glide toward the target, in seconds.
    const double Tau = 0.07;

    sealed class State
    {
        public double Target;
        public bool Running;
        public TimeSpan Last;
    }

    static readonly ConditionalWeakTable<ScrollViewer, State> States = new();
    static readonly List<ScrollViewer> Active = [];
    static bool _hooked;

    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(ScrollViewer), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent,
            new MouseWheelEventHandler(OnMouseWheel));
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.ManipulationBoundaryFeedbackEvent,
            new EventHandler<ManipulationBoundaryFeedbackEventArgs>(OnBoundaryFeedback));
        // A finger on the list takes over from a wheel glide still running.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewTouchDownEvent,
            new EventHandler<TouchEventArgs>((s, _) => Stop(s as ScrollViewer)), true);
    }

    static void Stop(ScrollViewer? sv)
    {
        if (sv is not null && States.TryGetValue(sv, out var st) && st.Running)
        {
            st.Running = false;
            Active.Remove(sv);
        }
    }

    // The text boxes' own one-line hosts keep their default behaviour.
    static bool Mine(ScrollViewer sv) =>
        sv.TemplatedParent is not TextBoxBase && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;

    static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || !Mine(sv)) return;
        if (sv.ReadLocalValue(ScrollViewer.PanningModeProperty) == DependencyProperty.UnsetValue)
            sv.PanningMode = PanningMode.VerticalFirst;
        // Default deceleration lets a flick fly far; slow it down a little.
        sv.PanningDeceleration = 0.003;
    }

    static void OnBoundaryFeedback(object? sender, ManipulationBoundaryFeedbackEventArgs e)
    {
        // Stop the whole window from being dragged when the list is at its end.
        if (sender is ScrollViewer sv && Mine(sv)) e.Handled = true;
    }

    static void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv || !Mine(sv)) return;
        if (sv.ScrollableHeight <= 0) return; // let an outer list scroll
        var st = States.GetOrCreateValue(sv);
        var from = st.Running ? st.Target : sv.VerticalOffset;
        var target = Math.Clamp(from - e.Delta * PixelsPerDelta, 0, sv.ScrollableHeight);
        // At the end already: pass the wheel on to an outer list.
        if (!st.Running && Math.Abs(target - sv.VerticalOffset) < 0.5) return;
        e.Handled = true;
        if (!SystemParameters.ClientAreaAnimation)
        {
            sv.ScrollToVerticalOffset(target);
            return;
        }
        st.Target = target;
        if (st.Running) return;
        st.Running = true;
        st.Last = TimeSpan.Zero;
        Active.Add(sv);
        if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
    }

    static void OnFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            var sv = Active[i];
            if (!States.TryGetValue(sv, out var st)) { Active.RemoveAt(i); continue; }
            var dt = st.Last == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((now - st.Last).TotalSeconds, 0, 0.1);
            st.Last = now;
            st.Target = Math.Min(st.Target, sv.ScrollableHeight);
            var diff = st.Target - sv.VerticalOffset;
            if (Math.Abs(diff) < 0.5 || !sv.IsVisible)
            {
                sv.ScrollToVerticalOffset(st.Target);
                st.Running = false;
                Active.RemoveAt(i);
                continue;
            }
            sv.ScrollToVerticalOffset(sv.VerticalOffset + diff * (1 - Math.Exp(-dt / Tau)));
        }
        if (Active.Count == 0) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    }
}
