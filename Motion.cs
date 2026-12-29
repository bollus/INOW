using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Inow;

internal static class Motion
{
    // Navigation and control feedback settle at their endpoints without overshoot.
    internal static DoubleAnimation Ease(double from, double to, int ms) => new(from, to,
        TimeSpan.FromMilliseconds(ms)) {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };
    internal static void To(Animatable target, DependencyProperty dp, double value, int ms)
    {
        double from = (double)target.GetValue(dp);
        target.BeginAnimation(dp, null);
        target.SetValue(dp, value);
        if (SystemParameters.ClientAreaAnimation && Math.Abs(from - value) > .0001)
            target.BeginAnimation(dp, Ease(from, value, ms));
    }
    internal static void FadeIn(UIElement view, int ms = 130)
    {
        if (SystemParameters.ClientAreaAnimation && view.IsVisible)
            view.BeginAnimation(UIElement.OpacityProperty, Ease(0, 1, ms));
    }
    internal static void FadeOut(UIElement view, Action finished)
    {
        if (!SystemParameters.ClientAreaAnimation || !view.IsVisible) { finished(); return; }
        var fade = Ease(view.Opacity, 0, 110);
        fade.FillBehavior = FillBehavior.HoldEnd;
        fade.Completed += (_,_) => {
            finished();
            view.BeginAnimation(UIElement.OpacityProperty, null);
        };
        view.BeginAnimation(UIElement.OpacityProperty, fade);
    }
    internal static void Navigate(FrameworkElement view, bool back = false)
    {
        if (!SystemParameters.ClientAreaAnimation || !view.IsVisible) return;
        var move = new TranslateTransform(back ? -8 : 8, 0);
        view.RenderTransform = move;
        To(move, TranslateTransform.XProperty, 0, 160);
        FadeIn(view, 110);
    }
}

// The selection is one moving shape behind all labels, including keyboard navigation.
public sealed class SegmentStrip : UniformGrid
{
    static readonly DependencyProperty PillProperty = DependencyProperty.Register("Pill", typeof(Brush), typeof(SegmentStrip),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty PositionProperty = DependencyProperty.Register("Position",typeof(double),
        typeof(SegmentStrip),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public SegmentStrip()
    {
        SetResourceReference(PillProperty, "PillFill");
        Rows = 1;
        AddHandler(ToggleButton.CheckedEvent,new RoutedEventHandler(Changed));
        Loaded += (_,_) => Move(false);
    }
    void Changed(object sender, RoutedEventArgs args) => Move(IsVisible && IsLoaded);
    void Move(bool animate)
    {
        int next = Children.Cast<RadioButton>().ToList().FindIndex(b => b.IsChecked == true);
        if (next < 0) return;
        double from = (double)GetValue(PositionProperty);
        BeginAnimation(PositionProperty, null);
        SetValue(PositionProperty,(double)next);
        if (animate && SystemParameters.ClientAreaAnimation && from != next)
            BeginAnimation(PositionProperty, Motion.Ease(from,next,160));
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Children.Count == 0) return;
        // Layout rounding can give adjacent options different pixel widths.
        // Interpolate the arranged edges so the selection and hover line up.
        double position = Math.Clamp((double)GetValue(PositionProperty), 0, Children.Count - 1);
        int index = (int)position;
        var a = Children[index];
        var b = Children[Math.Min(index + 1, Children.Count - 1)];
        double Lerp(double x, double y) => x + (y - x) * (position - index);
        double left = Lerp(VisualTreeHelper.GetOffset(a).X, VisualTreeHelper.GetOffset(b).X);
        var rect = new Rect(left, 0, Lerp(a.RenderSize.Width, b.RenderSize.Width), ActualHeight);
        if (rect.Width < 1 || rect.Height < 1) return;
        var shadow = new SolidColorBrush(Color.FromArgb(12, 15, 21, 34));
        for (int i=3; i>0; --i) {
            var shape = rect;
            shape.Inflate(i*.8, i*.7);
            shape.Offset(0, .8);
            dc.DrawGeometry(shadow, null, CornerProfile.Capsule(shape));
        }
        dc.DrawGeometry((Brush)GetValue(PillProperty), null, CornerProfile.Capsule(rect));
    }
}

public sealed class Switch : CheckBox
{
    protected override Size ArrangeOverride(Size arrangeBounds)
    {
        var result = base.ArrangeOverride(arrangeBounds);
        UpdateState(false);
        return result;
    }
    protected override void OnChecked(RoutedEventArgs e) { base.OnChecked(e); UpdateState(IsVisible); }
    protected override void OnUnchecked(RoutedEventArgs e) { base.OnUnchecked(e); UpdateState(IsVisible); }
    void UpdateState(bool animate)
    {
        if (GetTemplateChild("Knob") is not Border thumb || GetTemplateChild("Track") is not Border track) return;
        if (thumb.RenderTransform is not TranslateTransform { IsFrozen:false } position)
            thumb.RenderTransform = position = new TranslateTransform();
        double travel = track.ActualWidth - thumb.ActualWidth - 2 * VisualTreeHelper.GetOffset(thumb).X;
        var end = IsChecked == true ? Math.Max(0, travel) : 0;
        if (animate) Motion.To(position, TranslateTransform.XProperty,end,145);
        else position.X = end;
    }
}
