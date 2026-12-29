using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Inow;

internal enum Appearance { System, Light, Dark }

internal static class GlassTheme
{
    static ResourceDictionary? palette;
    public static bool IsDark { get; private set; }
    public static event Action? Changed;
    static bool WindowsIsDark()
    {
        try {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        } catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) {
            return false;
        }
    }
    public static void SetAppearance(Appearance mode)
    {
        bool dark = mode == Appearance.Dark || (mode == Appearance.System && WindowsIsDark());
        if (palette != null && dark == IsDark) return;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var next = new ResourceDictionary {
            Source = new Uri("pack://application:,,,/INOW;component/" + (dark ? "Dark.xaml" : "Light.xaml"))
        };
        if (palette == null) dictionaries.Add(next);
        else dictionaries[dictionaries.IndexOf(palette)] = next;
        palette = next;
        IsDark = dark;
        int value = tint < 0 ? DefaultTint : tint;
        tint = -1;
        Apply(value);
        Changed?.Invoke();
    }
    public const int DefaultTint = 55;
    public static readonly System.Windows.Media.Effects.DropShadowEffect Shadow = MakeShadow();
    static System.Windows.Media.Effects.DropShadowEffect MakeShadow()
    {
        var shadow = new System.Windows.Media.Effects.DropShadowEffect {
            BlurRadius = 11, ShadowDepth = 2, Direction = 270, Opacity = .27, Color = Color.FromRgb(16, 28, 59)
        };
        shadow.Freeze();
        return shadow;
    }
    static int tint = -1;

    // Keep text legible even when a popup floats over a black or patterned desktop.
    public static void Apply(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (value == tint) return;
        tint = value;
        var resources = Application.Current.Resources;
        Color Tint(byte minimum, byte r = 255, byte g = 255, byte b = 255)
            => Color.FromArgb((byte)(minimum + (255 - minimum) * value / 100), r, g, b);
        resources["SideGlass"] = new SolidColorBrush(IsDark ? Tint(117,19,27,46) : Tint(69,244,249,255));
        resources["ListGlass"] = new SolidColorBrush(IsDark ? Tint(132,29,38,60) : Tint(92));
        resources["ReadingGlass"] = new SolidColorBrush(IsDark ? Tint(161,22,28,45) : Tint(161,251,252,255));
        var card = new LinearGradientBrush { EndPoint = new Point(.8, 1) };
        card.GradientStops.Add(new(IsDark ? Tint(219,53,53,57) : Tint(211), 0));
        card.GradientStops.Add(new(IsDark ? Tint(197,35,35,39) : Tint(180,249,249,251), .56));
        card.GradientStops.Add(new(IsDark ? Tint(211,40,40,44) : Tint(193,247,247,249), 1));
        resources["CardGlass"] = card;
    }
}
