using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Inow;

// One animation clock drives the header, the exposed edges and each card in a group.
public sealed class StackMotion : Animatable
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(StackMotion), new PropertyMetadata(0d));
    public double Progress { get => (double)GetValue(ProgressProperty); private set => SetValue(ProgressProperty, value); }
    protected override Freezable CreateInstanceCore() => new StackMotion();
    internal bool Moving { get; private set; }
    internal bool ReserveRows { get; set; }
    int revision;
    internal void Move(bool open, bool animate, Action? completed = null)
    {
        int version = ++revision;
        double from = Progress, to = open ? 1 : 0;
        BeginAnimation(ProgressProperty, null);
        Progress = to;
        Moving = animate && SystemParameters.ClientAreaAnimation && Math.Abs(to - from) > .001;
        if (!Moving) { completed?.Invoke(); return; }
        var a = Motion.Ease(from, to, open ? 320 : 250);
        // A long constant-speed section avoids the 3x velocity spike of cubic ease-in-out.
        a.EasingFunction = null;
        a.AccelerationRatio = .20;
        a.DecelerationRatio = .38;
        a.Completed += (_,_) => {
            if (revision != version) return;
            Moving = false;
            completed?.Invoke();
        };
        BeginAnimation(ProgressProperty, a);
    }
}

// Keep the virtualising panel's row heights stable. Only the small subtree
// inside a slot changes height; later slots slide up to close the unused space.
public sealed class StackRow : Decorator
{
    readonly TranslateTransform shift = new();
    public StackRow()
    {
        RenderTransform = shift;
        DataContextChanged += (_,_) => shift.Y = 0;
    }
    internal void Offset(double y) => shift.Y = y;
    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        if (DataContext is not HistoryEntry item) return size;
        if (item.Reveal is { ReserveRows: true } && Child is StackReveal reveal)
            return new Size(size.Width, reveal.Child.DesiredSize.Height);
        if (item.Group is { Expanded: true, Motion.ReserveRows: true } && TemplatedParent is ListBoxItem row) {
            var header = (StackReveal)row.Template.FindName("GroupTitle",row);
            var frame = (Grid)row.Template.FindName("Frame",row);
            return new Size(size.Width, header.Child.DesiredSize.Height + frame.DesiredSize.Height);
        }
        return size;
    }
    protected override Size ArrangeOverride(Size size)
    {
        Child.Arrange(new Rect(0,0,size.Width,Child.DesiredSize.Height));
        return size;
    }
}

// Lay out the content at its final height once. Reveal it from behind the card above
// without stretching type, changing line breaks or exposing hidden hit targets.
public sealed class StackReveal : Decorator
{
    public static readonly DependencyProperty ContentOpacityProperty = DependencyProperty.Register(
        nameof(ContentOpacity), typeof(double), typeof(StackReveal), new PropertyMetadata(1d));
    public double ContentOpacity => (double)GetValue(ContentOpacityProperty);
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(StackReveal),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public bool IsHeader { get; set; }
    public bool Floating { get; set; }
    readonly ScaleTransform scale = new();
    Geometry? mask;
    Size maskSize;
    Geometry Mask(double width, double full)
    {
        // The child's bottom is aligned to the exposed height. Only the top
        // occluder matters, so its geometry is stable for the entire flight.
        var bounds = new Size(width,full);
        if (mask != null && maskSize == bounds) return mask;
        maskSize = bounds;
        if (IsHeader || width < 100) mask = new RectangleGeometry(new Rect(bounds));
        else {
            double edge = Floating ? 0 : -5, inset = Floating ? 0 : 8;
            var cover = CornerProfile.Shape(new Rect(inset,edge - 80,width - inset * 2,80),28);
            var reveal = new RectangleGeometry(new Rect(0,edge - 22,width,full - edge + 22));
            mask = Geometry.Combine(reveal,cover,GeometryCombineMode.Exclude,null);
        }
        mask.Freeze();
        return mask;
    }
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null) return default;
        Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        return new Size(Child.DesiredSize.Width, Child.DesiredSize.Height * Progress);
    }
    protected override Size ArrangeOverride(Size size)
    {
        if (Child == null) return size;
        double full = Child.DesiredSize.Height;
        Child.Arrange(new Rect(0, size.Height - full, size.Width, full));
        SetValue(ContentOpacityProperty, Math.Clamp((Progress - .27) / .61, 0, 1));
        if (Progress < 1) {
            if (Child.RenderTransform != scale) {
                Child.RenderTransformOrigin = new Point(.5,1);
                Child.RenderTransform = scale;
            }
            scale.ScaleX = scale.ScaleY = .94 + Progress * .06;
            Clip = Mask(size.Width,full);
        } else {
            Clip = null;
            if (Child.RenderTransform == scale) Child.ClearValue(RenderTransformProperty);
        }
        Opacity = IsHeader ? Math.Max(0, (Progress - .42) / .58) : Math.Min(1, Progress * 2.5);
        IsHitTestVisible = Progress >= .999;
        return size;
    }
}

// Draw only the part of each rear card outside its neighbour's continuous corners.
public sealed class StackTail : FrameworkElement
{
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(nameof(Count), typeof(int),
        typeof(StackTail), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double),
        typeof(StackTail), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty NearProperty = DependencyProperty.Register(nameof(Near), typeof(Brush),
        typeof(StackTail), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FarProperty = DependencyProperty.Register(nameof(Far), typeof(Brush),
        typeof(StackTail), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Brush Near { get => (Brush)GetValue(NearProperty); set => SetValue(NearProperty, value); }
    public Brush Far { get => (Brush)GetValue(FarProperty); set => SetValue(FarProperty, value); }
    public StackTail()
    {
        IsHitTestVisible = false;
        SetResourceReference(NearProperty,"StackNear");
        SetResourceReference(FarProperty,"StackFar");
    }
    int Depth => Math.Clamp(Count - 1, 0, 2);
    protected override Size MeasureOverride(Size available) => new(0, Depth * 8 * Math.Max(0, 1 - Progress / .24));
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 100 || ActualHeight < 1 || Depth == 0 || Progress >= .24) return;
        dc.PushOpacity(1 - Progress / .24);
        var front = CornerProfile.Shape(new Rect(0,-80,ActualWidth,80),28);
        for (int i = 1; i <= Depth; i++) {
            double dx = 13 * i;
            var behind = CornerProfile.Shape(new Rect(dx, -64, ActualWidth - 2 * dx,64 + ActualHeight * i / Depth),26);
            dc.DrawGeometry(i == 1 ? Near : Far,null,new CombinedGeometry(GeometryCombineMode.Exclude,behind,front));
            front = behind;
        }
        dc.Pop();
    }
}
