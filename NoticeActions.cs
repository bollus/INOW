using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Inow;

internal sealed record WebTarget(Uri Address, string Warning)
{
    internal string Source { get; init; } = "";
    // Preview and launch the same canonical URI, never the original notification text.
    internal static WebTarget? Parse(string text)
    {
        if ((!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
             !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            text.Contains('\\') || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.Port == 0 || uri.UserInfo.Length != 0 ||
            uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback) return null;
        int start = uri.Scheme.Length + 3;
        int end = text.IndexOfAny(['/', '?', '#'], start);
        if (text[start..(end < 0 ? text.Length : end)].IndexOfAny(['@','%']) >= 0) return null;
        try {
            string host = uri.IdnHost.ToLowerInvariant();
            var labels = host.Split('.');
            if (host.Length > 253 || labels.Length < 2 || labels.Any(l => l.Length is 0 or > 63 ||
                l[0] == '-' || l[^1] == '-' || l.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) ||
                labels[^1] is "localhost" or "local" or "internal" or "lan" or "home" or "arpa" ||
                !labels[^1].All(char.IsAsciiLetter) && !labels[^1].StartsWith("xn--", StringComparison.Ordinal))
                return null;
            var target = new UriBuilder(uri) { Host = host }.Uri;
            if (target.HostNameType != UriHostNameType.Dns || target.IsLoopback || target.Host != host)
                return null;
            var warnings = new List<string>();
            if (uri.Scheme == "http") warnings.Add("HTTP 连接未加密");
            if (labels.Any(l => l.StartsWith("xn--", StringComparison.Ordinal)) || uri.Host.Any(c => c > 127))
                warnings.Add("国际化域名可能含有形似字符");
            if (!uri.IsDefaultPort) warnings.Add("使用非常用端口");
            if (uri.Query.Contains("https", StringComparison.OrdinalIgnoreCase) ||
                uri.Query.Contains("http:", StringComparison.OrdinalIgnoreCase) ||
                uri.Query.Contains("http%3A", StringComparison.OrdinalIgnoreCase))
                warnings.Add("参数中包含另一个网址");
            if (Shorteners.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)))
                warnings.Add("短链接隐藏了最终地址");
            return new(target, string.Join("。", warnings));
        } catch (UriFormatException) { return null; }
          catch (ArgumentException) { return null; }
    }

    static readonly string[] Shorteners = [
        "t.cn", "bit.ly", "t.co", "tinyurl.com", "goo.gl", "suo.im", "url.cn", "dwz.cn",
        "is.gd", "ow.ly", "rebrand.ly", "cutt.ly", "shorturl.at", "aka.ms", "b23.tv"
    ];
}

internal sealed record NoticeActions(string? Code, WebTarget[] Links, string Kind = "验证码")
{
    static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(80));
    // Some SMS templates place an explicit web scheme directly after the numeric OTP.
    static readonly Regex Url = Pattern(@"(?:(?<![a-z0-9_./@%+-])(?<![a-z]:)|(?<=(?<![a-z0-9_./@%+-])[0-9０-９]{4,8})(?=https?://))(?:(?<scheme>https?://)|www\.|" +
        @"(?=(?:[a-z0-9-]+\.)+(?:com|net|org|cn|me|io|co|cc|ly|gl|gd|tv|app|xyz|link|ms|im)(?=[/?#])))" +
        @"[^\s<>""“”‘’'，。！？；、（）【】《》「」]+");

    internal static NoticeActions Read(string title, string subtitle, string message, string bundle = "")
    {
        var links = new List<WebTarget>();
        string Extract(string field, int limit)
        {
            // ANCS can cut any of the three fields at its individual byte limit.
            bool clipped = Encoding.UTF8.GetByteCount(field) >= limit - 3;
            string clean = Url.Replace(field, m => {
                string raw = m.Value.TrimEnd('.', ',', ';', '!', '，', '。');
                while (raw.EndsWith(')') && raw.Count(c => c == ')') > raw.Count(c => c == '('))
                    raw = raw[..^1];
                string original = raw;
                if (!m.Groups["scheme"].Success) raw = "https://" + raw;
                if (!m.Value.EndsWith("...", StringComparison.Ordinal) && !raw.Contains('…') &&
                    !raw.Contains('\uFFFD') && !(clipped && m.Index + m.Length == field.Length) &&
                    WebTarget.Parse(raw) is { } link &&
                    !links.Any(l => l.Address.AbsoluteUri == link.Address.AbsoluteUri)) links.Add(link with { Source = original });
                return " / ";
            });
            return clipped ? clean + "\uFFFD" : clean;
        }
        try {
            if ((long)title.Length + subtitle.Length + message.Length > 8192) return new(null, []);
            bool chat = Protocol.IsWeChat(bundle);
            string subject = Extract(title, 192), sub = Extract(subtitle, 192), body = Extract(message, 1024);
            var code = VerificationCode.Find(chat ? "" : subject, sub, body,
                bundle.Equals("com.apple.MobileSMS", StringComparison.OrdinalIgnoreCase));
            if (chat) {
                var token = WeChatTokens.Inspect(body);
                if (token.Kind == "候选") return new(null, links.ToArray());
                if (token.Value != null && token.Kind != "验证码")
                    return new(code == null || code == token.Value ? token.Value : null, links.ToArray(), token.Kind);
                code ??= token.Value;
            }
            return new(code, links.ToArray());
        } catch (RegexMatchTimeoutException) { return new(null, links.ToArray()); }
    }
}

