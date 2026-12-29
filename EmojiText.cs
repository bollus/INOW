using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Inow;

// Keep bindings on Value. WPF replaces inline images with object markers in Text.
public sealed class EmojiText : TextBlock
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(EmojiText),
        new PropertyMetadata("", (d, e) => ((EmojiText)d).Display((string?)e.NewValue ?? "")));

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    // Rebuild the presentation without changing the original string or its accessible name.
    internal void ResetInlines(string visibleText)
    {
        Inlines.Clear();
        Display(visibleText);
        AutomationProperties.SetName(this, Value);
    }

    internal bool ReplaceRun(string token, Inline replacement)
    {
        if (token.Length == 0) return false;
        foreach (var part in Inlines) {
            if (part is not Run run) continue;
            int at = run.Text.IndexOf(token, StringComparison.Ordinal);
            if (at < 0) continue;
            string raw = run.Text;
            if (at > 0) Inlines.InsertBefore(run, new Run(raw[..at]));
            Inlines.InsertBefore(run, replacement);
            if (at + token.Length < raw.Length) Inlines.InsertBefore(run, new Run(raw[(at + token.Length)..]));
            Inlines.Remove(run);
            return true;
        }
        return false;
    }

    void Display(string value)
    {
        AutomationProperties.SetName(this, value);
        int start = 0;
        for (int pos = 0; pos < value.Length;) {
            int length = StringInfo.GetNextTextElementLength(value.AsSpan(pos));
            var element = value.AsSpan(pos, length);
            pos += length;
            if (length == 1 && (element[0] < 0x2300 || element[0] > 0x3299)) continue;
            if (element.Contains('\uFE0E') || length > 32) continue;
            var bitmap = Artwork.Find(element.ToString());
            if (bitmap == null) continue;

            if (start == 0) Inlines.Clear();
            if (pos - length > start) Inlines.Add(new Run(value[start..(pos - length)]));
            var image = new Image {
                Source = bitmap, Width = FontSize * 1.18, Height = FontSize * 1.18,
                IsHitTestVisible = false, Margin = new Thickness(.5, 0, .5, 0)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            Inlines.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
            start = pos;
        }
        if (start == 0) Text = value;
        else if (start < value.Length) Inlines.Add(new Run(value[start..]));
    }

    // Accessed on the UI thread. Decompress only the emoji that actually appear.
    static class Artwork
    {
        static readonly ZipArchive archive = new(typeof(EmojiText).Assembly.GetManifestResourceStream("INOW.Emoji.zip")!);
        static readonly Dictionary<string, ZipArchiveEntry> files = archive.Entries.ToDictionary(
            e => string.Concat(e.Name[..^4].Split('-').Select(hex => char.ConvertFromUtf32(Convert.ToInt32(hex, 16)))));
        static readonly Dictionary<string, BitmapSource> images = new();

        internal static BitmapSource? Find(string element)
        {
            string key = element.Replace("\uFE0F", "");
            if (images.TryGetValue(key, out var cached)) return cached;
            if (!files.TryGetValue(key, out var file)) return null;
            // WPF defers decoding non-seekable ZIP streams even with OnLoad.
            using var stream = file.Open();
            using var png = new MemoryStream((int)file.Length);
            stream.CopyTo(png);
            png.Position = 0;
            var bitmap = BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bitmap.Freeze();
            images.Add(key, bitmap);
            return bitmap;
        }
    }
}
