using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using Microsoft.Win32;

namespace Inow;

internal static class LocalIcons
{
    internal static readonly string Folder = Path.Combine(AppData.Folder, "Icons");
    static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SizePx dimensions, uint flags, out IntPtr handle);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct SizePx { public int Width, Height; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    static BitmapSource? Installed(string id)
    {
        string? dir = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Tencent\Weixin", "InstallPath", null) as string;
        string? path = id.ToLowerInvariant() switch {
            "com.tencent.xin" when !string.IsNullOrEmpty(dir) && Path.IsPathFullyQualified(dir)
                && !dir.StartsWith(@"\\") => Path.Combine(dir, "Weixin.exe"),
            "com.tencent.mqq" => @"shell:AppsFolder\QQ",
            "ph.telegra.telegraph" => @"shell:AppsFolder\Telegram.TelegramDesktop",
            "net.whatsapp.whatsapp" => @"shell:AppsFolder\5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App",
            "com.microsoft.office.outlook" => @"shell:AppsFolder\Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows",
            _ => null
        };
        if (path == null) return null;
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0) return null;
        IntPtr icon = IntPtr.Zero;
        try {
            if (factory.GetImage(new SizePx { Width = 96, Height = 96 }, 4, out icon) != 0 || icon == IntPtr.Zero)
                return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(icon, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        } finally {
            if (icon != IntPtr.Zero) DeleteObject(icon);
            Marshal.ReleaseComObject(factory);
        }
    }

    static BitmapSource? Custom(string folder, string label)
    {
        if (label.Length is 0 or > 128 || label.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            label.Trim(' ', '.') != label) return null;
        var stem = label.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.StartsWith("COM") && stem.Length == 4 && char.IsDigit(stem[3])
            || stem.StartsWith("LPT") && stem.Length == 4 && char.IsDigit(stem[3])) return null;
        var matches = new[] { ".png", ".jpg", ".jpeg" }.Select(ext => Path.Combine(folder, label + ext)).Where(File.Exists).ToArray();
        if (matches.Length != 1 || new FileInfo(matches[0]).Length > 5_000_000) return null;
        using var input = File.OpenRead(matches[0]);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 96;
        bmp.StreamSource = input;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    internal static BitmapSource? Resolve(Notice item)
    {
        if (string.IsNullOrEmpty(item.Bundle)) return null;
        try {
            if (item.Bundle == "com.tencent.xin" && item.Title != Protocol.PrivateTitle) {
                var avatar = Custom(Path.Combine(Folder, "WeChat"), item.Title);
                if (avatar != null) return avatar;
            }
            var custom = Custom(Folder, item.Bundle);
            if (custom != null) return custom;
            if (!Cache.TryGetValue(item.Bundle, out var image))
                Cache[item.Bundle] = image = Installed(item.Bundle);
            return image;
        } catch (Exception) { return null; }
    }
}

internal sealed class NoticeBadge(Notice notice)
{
    byte Category => notice.Category;
    string Bundle => notice.Bundle;
    public string Kind => Icon != null ? "" : Bundle.ToLowerInvariant() switch {
        "com.apple.mobilecal" => "Calendar", "com.apple.reminders" => "Tasks", "com.apple.mobilemail" => "Mail",
        "" when notice.Source.StartsWith("INOW", StringComparison.Ordinal) => "Brand",
        "" when notice.Source.StartsWith("日历",StringComparison.Ordinal) => "Calendar",
        "" when notice.Source.StartsWith("邮件",StringComparison.Ordinal) => "Mail",
        _ => ""
    };
    public string Day => DateTime.Today.Day.ToString();
    public string Weekday => "周" + "日一二三四五六"[(int)DateTime.Today.DayOfWeek];
    public BitmapSource? Icon { get; } = LocalIcons.Resolve(notice);
    public string Glyph => Bundle.ToLowerInvariant() switch {
        "com.apple.reminders" => "\uE9D5", "com.xiaomi.mihome" => "\uE80F",
        _ => Category switch { 1 or 2 => "\uE717", 4 => "\uE8BD", 5 => "\uE787", 6 => "\uE715", _ => "\uEA8F" }
    };
    static Brush Gradient(uint top, uint bottom)
    {
        Color Rgb(uint x) => Color.FromRgb((byte)(x >> 16), (byte)(x >> 8), (byte)x);
        var brush = new LinearGradientBrush(Rgb(top), Rgb(bottom), 83);
        brush.Freeze();
        return brush;
    }
    static readonly Brush Green = Gradient(0x5DE781, 0x04B949), Red = Gradient(0xFF916B, 0xFF354B),
        Indigo = Gradient(0xA486FF, 0x6252E9), Blue = Gradient(0x55C5FF, 0x0071FE),
        Orange = Gradient(0xFFCE4F, 0xFF8B0D), Mint = Gradient(0x3FEBCB, 0x00AD9D);
    public Brush Accent => Bundle.ToLowerInvariant() switch {
        "com.apple.reminders" => Orange, "com.xiaomi.mihome" => Mint,
        _ => Category switch { 1 or 2 or 4 => Green, 5 => Red, 6 or 255 => Blue, _ => Indigo }
    };
}
