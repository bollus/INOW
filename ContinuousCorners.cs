using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Inow;

// A corner is a local superellipse. Keep the diagonal inset of the original
// circular radius while letting the bend start farther along each straight edge.
internal readonly record struct CornerProfile(double X, double Y, bool RoundX, bool RoundY)
{
    const double Reach = 1.419747773040266;

    internal static CornerProfile For(Size size, double radius)
    {
        double x = size.Width / 2, y = size.Height / 2;
        double r = Math.Min(radius, Math.Min(x, y));
        // Where opposite corners meet there is no straight side. Use a
        // quadratic exponent on that axis to keep the ends of pills round.
        return new(Math.Min(x, r * Reach), Math.Min(y, r * Reach), r == x, r == y);
    }

    internal static Geometry Shape(Rect rect, double radius) => Shape(rect, new CornerRadius(radius));

    internal static Geometry Capsule(Rect rect)
    {
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return Geometry.Empty;
        double r = rect.Height / 2;
        if (rect.Width <= rect.Height) return Shape(rect, r);
        double lead = Math.Min(.2 * r, (rect.Width - rect.Height) / 2);
        var path = new StreamGeometry();
        using (var dc = path.Open()) {
            void End(double cx, double y, int direction)
            {
                Point P(double u, double v) => new(cx + direction * r * u, y + direction * r * v);
                dc.LineTo(new Point(cx - direction * lead, y), true, true);
                // In radius units, the tangent at (.6, .2) meets the top at (1/3, 0).
                // The other control at 1/18 gives curvature 1/r at the arc and
                // collinear controls give zero curvature at the straight edge.
                dc.BezierTo(P(1d/18, 0), P(1d/3, 0), P(.6, .2), true, true);
                dc.ArcTo(P(.6, 1.8), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                dc.BezierTo(P(1d/3, 2), P(1d/18, 2), new Point(cx - direction * lead, y + direction * 2 * r), true, true);
            }
            dc.BeginFigure(new Point(rect.X + rect.Width / 2, rect.Top), true, true);
            End(rect.Right - r, rect.Top, 1);
            End(rect.Left + r, rect.Bottom, -1);
        }
        path.Freeze();
        return path;
    }

    internal static Geometry Shape(Rect rect, CornerRadius radii)
    {
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return Geometry.Empty;
        if (rect.Width == rect.Height && radii.TopLeft >= rect.Width / 2 &&
            radii == new CornerRadius(radii.TopLeft)) {
            var circle = new EllipseGeometry(rect);
            circle.Freeze();
            return circle;
        }
        var path = new StreamGeometry();
        using (var dc = path.Open()) {
            dc.BeginFigure(new Point(rect.X + rect.Width / 2, rect.Top), true, true);
            For(rect.Size, radii.TopRight).Draw(dc, rect.TopRight, 1, -1);
            For(rect.Size, radii.BottomRight).Draw(dc, rect.BottomRight, 1, 1);
            For(rect.Size, radii.BottomLeft).Draw(dc, rect.BottomLeft, -1, 1);
            For(rect.Size, radii.TopLeft).Draw(dc, rect.TopLeft, -1, -1);
        }
        path.Freeze();
        return path;
    }

    void Draw(StreamGeometryContext dc, Point corner, int sx, int sy)
    {
        if (X <= 0 || Y <= 0) { dc.LineTo(corner, true, false); return; }
        double dx = X * sx, dy = Y * sy;
        bool reverse = sx == sy;
        Point P(double x, double y) => new(corner.X + dx * (x - 1), corner.Y + dy * (y - 1));
        Point start = P(0, 1), end = P(1, 0);
        dc.LineTo(reverse ? end : start, true, true);
        if (RoundX || RoundY) {
            // The two halves of a capsule are reflected at the tip.
            var a = P(RoundX ? 1 : .2803, 1);
            var b = P(1, RoundY ? 1 : .2803);
            if (reverse) dc.BezierTo(b, a, start, true, true);
            else dc.BezierTo(a, b, end, true, true);
            return;
        }
        // Cubic fit to x^3 + y^3 = 1. The first three points are collinear
        // at each straight join (zero curvature). Mirrored halves meet at
        // 45 degrees with identical curvature and tangent at the diagonal.
        const double middle = .7937005259840998; // cube root of 1/2
        const double inner = 2 * middle - 1, outer = .2729;
        Point Q(double x, double y) => reverse ? P(y, x) : P(x, y);
        dc.BezierTo(Q(outer, 1), Q(inner, 1), Q(middle, middle), true, true);
        dc.BezierTo(Q(1, inner), Q(1, outer), Q(1, 0), true, true);
    }
}

// Preserve Border's layout and hit testing, drawing the fill and inside stroke
// with the same outline used by the glass, clips and window.
public sealed class ContinuousBorder : Border
{
    public static readonly DependencyProperty IsCapsuleProperty = DependencyProperty.Register(
        nameof(IsCapsule), typeof(bool), typeof(ContinuousBorder),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsCapsule
    {
        get => (bool)GetValue(IsCapsuleProperty);
        set => SetValue(IsCapsuleProperty, value);
    }

    Geometry Outline(Rect rect, CornerRadius radii) =>
        IsCapsule ? CornerProfile.Capsule(rect) : CornerProfile.Shape(rect, radii);

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        var r = CornerRadius;
        if (Background != null) dc.DrawGeometry(Background, null, Outline(rect, r));
        double width = BorderThickness.Left;
        if (BorderBrush == null || width <= 0) return;
        var half = width / 2;
        rect.Inflate(-half, -half);
        var inset = new CornerRadius(Math.Max(0, r.TopLeft - half), Math.Max(0, r.TopRight - half),
            Math.Max(0, r.BottomRight - half), Math.Max(0, r.BottomLeft - half));
        dc.DrawGeometry(null, new Pen(BorderBrush, width), Outline(rect, inset));
    }
}
