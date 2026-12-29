using System;
using System.Drawing;
using Vortice.DirectComposition;

namespace Inow;

// DirectComposition runs the transform and the rounded clip on the desktop
// compositor's clock. WPF only lays out the final window, once.
internal sealed class ZoomComposition : IDisposable
{
    internal const double Duration = .22;
    readonly IDCompositionDevice device;
    readonly IDCompositionTarget target;

    public ZoomComposition(IntPtr host)
    {
        // Both textures already belong to layered windows. No D3D drawing device is needed.
        device = DComp.DCompositionCreateDevice<IDCompositionDevice>(null!);
        try { device.CreateTargetForHwnd(host, true, out target).CheckError(); }
        catch { device.Dispose(); throw; }
    }

    // One cubic in seconds; zero final velocity and no overshoot.
    IDCompositionAnimation Curve(float start, float end)
    {
        var curve = device.CreateAnimation();
        try {
            float d = end - start, k = 1f / (float)Duration;
            curve.AddCubic(0, start, .8f * d * k, 1.4f * d * k * k, -1.2f * d * k * k * k).CheckError();
            curve.End(Duration, end).CheckError();
            return curve;
        } catch { curve.Dispose(); throw; }
    }

    public void Play(IntPtr oldWindow, IntPtr newWindow, Rectangle from, Rectangle to, float radius, bool restoring)
    {
        using var root = device.CreateVisual();
        using var group = device.CreateVisual();
        using var x = Curve(from.X, to.X);
        using var y = Curve(from.Y, to.Y);
        group.SetOffsetX(x).CheckError();
        group.SetOffsetY(y).CheckError();
        root.AddVisual(group, true, null).CheckError();
        target.SetRoot(root).CheckError();

        using var width = Curve(from.Width, to.Width);
        using var height = Curve(from.Height, to.Height);
        // DirectComposition clips only support ellipses. Intersect tangent
        // ellipses to approximate the cubic profile during the transition.
        // The animation stays entirely on the compositor, including the radii.
        void Clip(IDCompositionVisual visual, float rx, float ry)
        {
            using var clip = device.CreateRectangleClip();
            using var cx = Curve(restoring ? 0 : radius * rx, restoring ? radius * rx : 0);
            using var cy = Curve(restoring ? 0 : radius * ry, restoring ? radius * ry : 0);
            clip.SetLeft(0f).CheckError();
            clip.SetTop(0f).CheckError();
            clip.SetRight(width).CheckError();
            clip.SetBottom(height).CheckError();
            clip.SetTopLeftRadiusX(cx).CheckError();
            clip.SetTopLeftRadiusY(cy).CheckError();
            clip.SetTopRightRadiusX(cx).CheckError();
            clip.SetTopRightRadiusY(cy).CheckError();
            clip.SetBottomLeftRadiusX(cx).CheckError();
            clip.SetBottomLeftRadiusY(cy).CheckError();
            clip.SetBottomRightRadiusX(cx).CheckError();
            clip.SetBottomRightRadiusY(cy).CheckError();
            visual.SetClip(clip).CheckError();
            visual.SetBorderMode(BorderMode.Soft).CheckError();
        }
        Clip(group, 1, 1);
        using var horizontal = device.CreateVisual();
        using var vertical = device.CreateVisual();
        using var innerHorizontal = device.CreateVisual();
        using var content = device.CreateVisual();
        group.AddVisual(horizontal, true, null).CheckError();
        horizontal.AddVisual(vertical, true, null).CheckError();
        vertical.AddVisual(innerHorizontal, true, null).CheckError();
        innerHorizontal.AddVisual(content, true, null).CheckError();
        Clip(horizontal, 1.102f, .8774f);
        Clip(vertical, .8774f, 1.102f);
        Clip(innerHorizontal, 1.212f, .6802f);
        Clip(content, .6802f, 1.212f);

        void Layer(IntPtr window, Size pixels, bool incoming)
        {
            using var visual = device.CreateVisual();
            using var surface = device.CreateSurfaceFromHwnd(window);
            visual.SetContent(surface).CheckError();
            visual.SetBitmapInterpolationMode(BitmapInterpolationMode.Linear).CheckError();
            using var scale = device.CreateScaleTransform();
            using var sx = Curve((float)from.Width / pixels.Width, (float)to.Width / pixels.Width);
            using var sy = Curve((float)from.Height / pixels.Height, (float)to.Height / pixels.Height);
            scale.SetScaleX(sx).CheckError();
            scale.SetScaleY(sy).CheckError();
            visual.SetTransform(scale).CheckError();
            using var effect = device.CreateEffectGroup();
            using var fade = device.CreateAnimation();
            float a = incoming ? 0 : 1, b = 1 - a;
            // The incoming layer covers the outgoing one before the latter fades.
            // Switch near peak speed, while both textures are close in scale.
            const float blend = .020f;
            double begin = (restoring ? .114 : .072) + (incoming ? 0 : blend);
            fade.AddCubic(0, a, 0, 0, 0).CheckError();
            fade.AddCubic(begin, a, (b - a) / blend, 0, 0).CheckError();
            fade.End(begin + blend, b).CheckError();
            effect.SetOpacity(fade).CheckError();
            visual.SetEffect(effect).CheckError();
            content.AddVisual(visual, false, null).CheckError();
        }

        Layer(oldWindow, from.Size, false);
        Layer(newWindow, to.Size, true);
        device.Commit().CheckError();
        device.WaitForCommitCompletion().CheckError();
    }

    public void Dispose()
    {
        target.Dispose();
        device.Dispose();
    }
}
