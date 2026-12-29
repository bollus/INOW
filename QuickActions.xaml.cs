using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Linq;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Inow;

public partial class QuickActions : UserControl
{
    NoticeActions actions = new(null, []);
    internal Action<string> Copy { get; set; } = CopyPrivate;
    int revision;
    bool compact;
    EmojiText body = null!;
    internal Hyperlink? InlineLink { get; private set; }
    internal bool HasOverflow => Overflow.Children.Count > 0 && Visibility == Visibility.Visible;

    public QuickActions() => InitializeComponent();

    internal void Attach(EmojiText target, bool compact = false)
    {
        body = target;
        this.compact = compact;
        string ink = compact ? "NotificationBody" : "BodyInk";
        CopyButton.SetResourceReference(ForegroundProperty, ink);
        LinkButton.SetResourceReference(ForegroundProperty, ink);
        Watch(CopyButton, CopyGlyph);
        Watch(LinkButton, LinkGlyph);
        static void Watch(Button target, UIElement glyph)
        {
            target.MouseEnter += (_, _) => Emphasize(target, glyph);
            target.MouseLeave += (_, _) => Emphasize(target, glyph);
            target.IsKeyboardFocusedChanged += (_, _) => Emphasize(target, glyph);
        }
    }

    static void Emphasize(Button target, UIElement glyph, bool animate = true) =>
        Fade(glyph, target.IsMouseOver || target.IsKeyboardFocused ? 1 : .62, animate);

    static void Fade(UIElement face, double to, bool animate)
    {
        if (animate && (double)face.GetAnimationBaseValue(OpacityProperty) == to) return;
        double from = face.Opacity;
        face.Opacity = to;
        face.BeginAnimation(OpacityProperty, animate && face.IsVisible && SystemParameters.ClientAreaAnimation && from != to
            ? Motion.Ease(from, to, 145) : null);
    }

    internal void Set(string title, string subtitle, string message, string bundle)
    {
        ++revision;
        actions = NoticeActions.Read(title, subtitle, message, bundle);
        string text = string.Join(compact ? " · " : "\n",
            new[] { WeChatTokens.Display(bundle, subtitle), WeChatTokens.Display(bundle, message) }.Where(s => s.Length > 0));
        string code = actions.Code ?? "";
        Emphasize(CopyButton, CopyGlyph, false);
        Emphasize(LinkButton, LinkGlyph, false);
        var link = actions.Links.Length == 1 ? actions.Links[0] : null;
        string caption = actions.Kind == "密钥" && code.Length >= 4 ? WeChatTokens.Mask(code) : code;
        CopyLabel.Text = caption;
        LinkLabel.Text = link?.Address.IdnHost ?? "";
        CopyButton.ToolTip = code.Length == 0 ? null : "复制" + actions.Kind + " " + caption;
        LinkButton.ToolTip = link == null ? "查看全部链接" : "查看链接 · " + link.Address.IdnHost;
        AutomationProperties.SetName(LinkButton, LinkButton.ToolTip.ToString());
        // A notification containing both actions always has a separate link row.
        // Move only addresses at the edges. Prose between URLs must remain intact.
        string visible = text;
        if ((code.Length > 0 || actions.Links.Length > 1) && actions.Links.Length > 0)
            visible = WithoutEdgeAddresses(text, actions.Links);
        ResetBody(text, visible);
        body.Visibility = visible.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        InlineLink = null;
        bool hasCode = code.Length > 0, hasLink = actions.Links.Length > 0;
        if (compact) body.MaxHeight = 88;
        if (!hasCode && !hasLink) {
            Visibility = Visibility.Collapsed;
            ShowFeedback(null, false);
            return;
        }

        // Only replace an unambiguous original token. Never make a substring of a different
        // number, address or email clickable just because it matches the extracted code.
        bool Unique(string token)
        {
            int i = visible.IndexOf(token, StringComparison.Ordinal);
            return token.Length > 0 && i >= 0 && i == visible.LastIndexOf(token, StringComparison.Ordinal);
        }
        CopyButton.Height = LinkButton.Height = compact ? 22 : 24;
        LinkButton.MinHeight = 0;
        CopyButton.FontSize = LinkButton.FontSize = body.FontSize;
        if (!hasCode && link != null && Unique(link.Source)) {
            if (compact) {
                // The full canonical address is always shown before launch.
                if (Fits(link.Address.IdnHost)) Embed(LinkSlot, link.Source);
            } else {
                var span = new Hyperlink(new Run(link.Source)) {
                    ToolTip = LinkButton.ToolTip, FontSize = body.FontSize - 1
                };
                span.SetResourceReference(TextElement.ForegroundProperty, "BodyInk");
                span.SetResourceReference(Inline.TextDecorationsProperty, "LinkRule");
                span.Click += Review;
                span.MouseEnter += (_, _) => span.SetResourceReference(TextElement.BackgroundProperty, "InlineHover");
                span.MouseLeave += (_, _) => span.ClearValue(TextElement.BackgroundProperty);
                var line = new Span();
                int position = text.IndexOf(link.Source, StringComparison.Ordinal);
                if (position > 0 && text[position - 1] != '\n') line.Inlines.Add(new LineBreak());
                line.Inlines.Add(span);
                if (body.ReplaceRun(link.Source, line)) InlineLink = span;
            }
        }
        string? original = actions.Kind == "验证码" ? VerificationCode.OriginalToken(visible, code) : caption;
        if (hasCode && original is string token && Unique(token) && (!compact || Fits(caption)) &&
            !actions.Links.Any(l => l.Source.Contains(token, StringComparison.Ordinal) && visible.Contains(l.Source, StringComparison.Ordinal)))
            Embed(CopySlot, token);

        if (compact) {
            // Measure using the real text column, including its inline icons, before applying
            // the four-line cap. A clipped action belongs in the visible overflow row.
            body.MaxHeight = double.PositiveInfinity;
            body.Measure(new Size(Popup.TextWidth, double.PositiveInfinity));
            bool overflow = (hasCode && CopySlot.Parent == null) || (hasLink && LinkSlot.Parent == null);
            if (body.DesiredSize.Height - body.Margin.Top - body.Margin.Bottom > (overflow ? 44 : 88))
                ResetBody(text, visible);
        }
        if (hasCode && CopySlot.Parent == null) {
            CopyLabel.Text = "复制 " + (caption.Length > 22 ? actions.Kind + " · " + caption[^4..] : caption);
            AddBelow(CopySlot, CopyButton);
        }
        if (hasLink && InlineLink == null && LinkSlot.Parent == null) {
            LinkLabel.Text = link == null ? $"查看 {actions.Links.Length} 个链接" :
                visible == text ? "查看链接" : !compact ? link.Source :
                Fits(link.Address.IdnHost) ? link.Address.IdnHost : "查看链接";
            AddBelow(LinkSlot, LinkButton);
        }
        Visibility = Overflow.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (compact) body.MaxHeight = Overflow.Children.Count switch { 0 => 88, 1 => 44, _ => 22 };
        ShowFeedback(null, false);
    }

    bool Fits(string host)
    {
        var domain = new FormattedText(host, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(body.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            body.FontSize, body.Foreground, VisualTreeHelper.GetDpi(body).PixelsPerDip);
        return domain.Width < Popup.TextWidth - 36;
    }

    static string WithoutEdgeAddresses(string text, WebTarget[] links)
    {
        if (links.Length == 1 && text.StartsWith(links[0].Source, StringComparison.Ordinal)) {
            int next = links[0].Source.Length;
            if (next < text.Length && char.IsWhiteSpace(text[next]))
                return text[next..].TrimStart(' ', '\r', '\n', '\t', '·');
        }
        int end = text.Length;
        for (int i = links.Length - 1; i >= 0; --i) {
            while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || "，,。;；、".Contains(text[end - 1]))) --end;
            string source = links[i].Source;
            if (source.Length == 0 || !text.AsSpan(0, end).EndsWith(source, StringComparison.Ordinal)) return text;
            end -= source.Length;
        }
        return text[..end].TrimEnd(' ', '\r', '\n', '，', ',', '、', '·');
    }

    void ResetBody(string text, string visible)
    {
        Overflow.Children.Clear();
        foreach (var slot in new[] { CopySlot, LinkSlot }) {
            if (slot.Parent is Border wrapper) wrapper.Child = null;
            slot.Margin = new Thickness(0);
        }
        if (body.Value != text) {
            body.Value = text;
            if (visible == text) return;
        }
        body.ResetInlines(visible);
    }

    void Embed(Grid slot, string token)
    {
        // Reattach through a fresh visual parent to resume WPF layout after leaving the panel.
        // Keep the paragraph's line height out of the button. Its natural text line is
        // centered inside the hit area, so expose that line's baseline to the paragraph.
        var wrapper = new Border { Child = slot, UseLayoutRounding = false };
        TextBlock.SetLineHeight(wrapper, double.NaN);
        var button = slot == CopySlot ? CopyButton : LinkButton;
        double baseline = button.Height / 2 + body.FontSize * (body.FontFamily.Baseline - body.FontFamily.LineSpacing / 2);
        TextBlock.SetBaselineOffset(wrapper, baseline);
        var inline = new InlineUIContainer(wrapper) { BaselineAlignment = BaselineAlignment.Baseline };
        if (!body.ReplaceRun(token, inline)) wrapper.Child = null;
    }

    void AddBelow(Grid slot, Button button)
    {
        button.Height = compact ? 26 : 30;
        button.FontSize = compact ? 13 : 14;
        if (button == LinkButton && !compact) {
            button.MinHeight = 30;
            button.Height = double.NaN;
        }
        slot.Margin = new Thickness(0, compact ? 10 : 12, 0, 0);
        Overflow.Children.Add(slot);
    }

    void ShowFeedback(bool? success, bool animate = true)
    {
        animate &= CopyButton.IsVisible && SystemParameters.ClientAreaAnimation;
        Tick.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
        if (success is bool copied) {
            FeedbackLabel.Text = copied ? "已复制" : "请重试";
            Tick.Visibility = copied ? Visibility.Visible : Visibility.Hidden;
            Retry.Visibility = copied ? Visibility.Hidden : Visibility.Visible;
            if (copied && animate) {
                // A dash and its gap each cover the whole vector checkmark.
                Tick.BeginAnimation(Shape.StrokeDashOffsetProperty,
                    new DoubleAnimation(Tick.StrokeDashArray[0], 0, TimeSpan.FromMilliseconds(280)) {
                        DecelerationRatio = .35, FillBehavior = FillBehavior.Stop
                    });
            }
        }
        AutomationProperties.SetName(CopyButton, success.HasValue ? FeedbackLabel.Text : CopyButton.ToolTip as string ?? "");
        Fade(CopyContents, success.HasValue ? 0 : 1, animate);
        Fade(Feedback, success.HasValue ? 1 : 0, animate);
    }

    internal static void CopyPrivate(string value)
    {
        var data = new DataObject();
        data.SetText(value, TextDataFormat.UnicodeText);
        // Ask Windows to omit the code from clipboard history and cross-device sync.
        using var marker = new MemoryStream(new byte[] { 1, 0, 0, 0 });
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", marker, false);
        Clipboard.SetDataObject(data, true);
    }

    async void CopyCode(object sender, RoutedEventArgs e)
    {
        if (actions.Code is not { } code) return;
        int current = ++revision;
        bool copied;
        try { Copy(code); copied = true; }
        catch (Exception) { copied = false; }
        if (current != revision) return;
        ShowFeedback(copied);
        await Task.Delay(1600);
        if (current != revision) return;
        ShowFeedback(null);
    }

    void Review(object sender, RoutedEventArgs e)
    {
        if (actions.Links.Length == 0) return;
        // The preview owns a snapshot even if the toast times out or a message is edited.
        var preview = new LinkPreview(actions.Links);
        if (Window.GetWindow(body) is HistoryWindow history) preview.Owner = history;
        preview.Show();
        preview.Activate();
    }
}
