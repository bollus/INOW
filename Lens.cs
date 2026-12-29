using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Inow;

internal sealed class LensEffect : ShaderEffect
{
    static readonly PixelShader Shader = Load();
    static PixelShader Load()
    {
        var shader = new PixelShader { UriSource = new Uri("pack://application:,,,/INOW;component/Lens.ps") };
        shader.Freeze();
        return shader;
    }
    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(LensEffect), 0, SamplingMode.Bilinear);
    public static readonly DependencyProperty MetricsProperty = DependencyProperty.Register("Metrics",
        typeof(Point4D), typeof(LensEffect), new UIPropertyMetadata(new Point4D(1,1,1,1), PixelShaderConstantCallback(0)));
    public static readonly DependencyProperty ProfileProperty = DependencyProperty.Register("Profile",
        typeof(Point4D), typeof(LensEffect), new UIPropertyMetadata(new Point4D(1,1,1,1), PixelShaderConstantCallback(1)));
    public LensEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(MetricsProperty);
        UpdateShaderValue(ProfileProperty);
    }
    public void Resize(Size size, double r)
    {
        var p = CornerProfile.For(size, r);
        SetValue(MetricsProperty, new Point4D(size.Width, size.Height, p.X, p.Y));
        SetValue(ProfileProperty, new Point4D(p.RoundX ? 0 : 1, p.RoundY ? 0 : 1, Math.Min(12, r*.6), 1 / Math.Max(r, .01)));
    }
}

// The background and its diffused mip are shared by all the visible lenses.
// Never read pixels from another window, the desktop or the user's notifications.
internal sealed class GlassScene
{
    public readonly FrameworkElement Root;
    public readonly BitmapSource Blurred;
    public GlassScene(FrameworkElement root, Brush art)
    {
        Root = root;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(art, null, new Rect(-20, -20, 1000, 680));
        var plane = new Border { Background = new VisualBrush(visual), Width = 1000, Height = 680, Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian } };
        plane.Measure(new Size(1000,680));
        plane.Arrange(new Rect(-20,-20,1000,680));
        var bmp = new RenderTargetBitmap(960, 640, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(plane);
        bmp.Freeze();
        Blurred = bmp;
    }
}

public sealed class Lens : Grid
{
    internal static readonly DependencyProperty SceneProperty = DependencyProperty.RegisterAttached(
        "Scene", typeof(GlassScene), typeof(Lens), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits,
            (d,e) => {
                if (d is Lens { map: { } map } && e.NewValue is GlassScene scene) map.ImageSource = scene.Blurred;
            }));
    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Brush),
        typeof(Lens), new PropertyMetadata(null, (d, e) => ((Lens)d).wash.Background = (Brush)e.NewValue));
    public Brush Tint { get => (Brush)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public double Radius { get; set; } = 28;
    public bool IsCapsule { get; set; }
    public bool Flat { get; set; }
    public bool NoShadow { get; set; }
    readonly Grid sample = new();
    readonly Border wash = new();
    readonly ContinuousBorder shade = new() { Background = new SolidColorBrush(Color.FromArgb(34,24,39,74)) };
    // One specular edge, exactly on the clip path. Never stack offset outlines.
    readonly ContinuousBorder light = new() { UseLayoutRounding = false, BorderThickness = new Thickness(.75) };
    readonly ContinuousBorder glow = new() { UseLayoutRounding = false, BorderThickness = new Thickness(.75) };
    readonly RadialGradientBrush glint = new(Color.FromArgb(86,255,255,255), Color.FromArgb(0,255,255,255));
    readonly Grid clip = new() { ClipToBounds = true };
    ImageBrush? map;
    internal Rect SampleRegion => map?.Viewbox ?? Rect.Empty;
    LensEffect? lens;
    FrameworkElement? owner;

    public Lens()
    {
        IsHitTestVisible = false;
        Children.Add(shade);
        Children.Add(clip);
        clip.Children.Add(sample);
        sample.Children.Add(wash);
        Children.Add(light);
        Children.Add(glow);
        light.SetResourceReference(OpacityProperty, "EdgeBrightness");
        light.BorderBrush = new LinearGradientBrush(new GradientStopCollection {
            new(Color.FromArgb(124,255,255,255),0), new(Color.FromArgb(62,255,255,255),.21),
            new(Color.FromArgb(0,255,255,255),.46), new(Color.FromArgb(25,255,255,255),.78),
            new(Color.FromArgb(93,255,255,255),1)}, new Point(0,.05), new Point(1,.95));
        glow.BorderBrush = glint;
        glow.Opacity = 0;
        Loaded += Attach;
        Unloaded += Detach;
        SizeChanged += (_,_) => Resize();
    }
    void Attach(object sender, RoutedEventArgs args)
    {
        if (!NoShadow) shade.Effect = GlassTheme.Shadow;
        else shade.Visibility = Visibility.Collapsed;
        if (!Flat && GetValue(SceneProperty) is GlassScene scene) {
            map = new ImageBrush(scene.Blurred) { Stretch = Stretch.Fill };
            sample.Background = map;
            if (RenderCapability.IsPixelShaderVersionSupported(2, 0) || RenderCapability.IsPixelShaderVersionSupportedInSoftware(2, 0))
                sample.Effect = lens = new LensEffect();
            LayoutUpdated += Track;
            Track(null, EventArgs.Empty);
        }
        if (Parent is FrameworkElement parent) {
            owner = parent;
            owner.MouseMove += Follow;
            owner.MouseLeave += Leave;
        }
        Resize();
    }
    void Detach(object sender, RoutedEventArgs args)
    {
        LayoutUpdated -= Track;
        if (owner != null) { owner.MouseMove -= Follow; owner.MouseLeave -= Leave; owner = null; }
        glow.Opacity = 0;
    }
    void Follow(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (!SystemParameters.ClientAreaAnimation || ActualWidth < 1 || ActualHeight < 1) return;
        var p = args.GetPosition(this);
        glint.GradientOrigin = glint.Center = new Point(p.X / ActualWidth, p.Y / ActualHeight);
        glow.Opacity = light.Opacity;
    }
    void Leave(object sender, System.Windows.Input.MouseEventArgs args) => glow.Opacity = 0;
    void Resize()
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        var r = Math.Min(Radius, Math.Min(ActualWidth, ActualHeight) * .5);
        shade.IsCapsule = light.IsCapsule = glow.IsCapsule = IsCapsule;
        shade.CornerRadius = light.CornerRadius = glow.CornerRadius = new CornerRadius(r);
        glint.RadiusX = 118 / ActualWidth; glint.RadiusY = 118 / ActualHeight;
        clip.Clip = IsCapsule ? CornerProfile.Capsule(new Rect(RenderSize)) : CornerProfile.Shape(new Rect(RenderSize), r);
        lens?.Resize(RenderSize, r);
    }
    void Track(object? sender, EventArgs e)
    {
        if (map == null || GetValue(SceneProperty) is not GlassScene scene) return;
        var root = scene.Root;
        if (root.ActualWidth <= 0 || root.ActualHeight <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        // Keep the sampling origin in layout coordinates, just like ActualWidth
        // and ActualHeight. TranslatePoint also includes transient render animations
        // that can end without another LayoutUpdated event.
        var p = new Vector();
        for (Visual? node = this; node != root; node = VisualTreeHelper.GetParent(node) as Visual) {
            if (node == null) return;
            p += VisualTreeHelper.GetOffset(node);
        }
        var box = new Rect(p.X/root.ActualWidth,p.Y/root.ActualHeight,ActualWidth/root.ActualWidth,ActualHeight/root.ActualHeight);
        if (box != map.Viewbox) map.Viewbox = box;
    }
}
