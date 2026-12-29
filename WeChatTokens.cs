using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Inow;

// Only interpret chat text supplied by ANCS. Never use a display name or a URL as a credential.
internal static class WeChatTokens
{
    static Regex Rule(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(60));
    static readonly Regex Keys = Rule(
        @"(?<![a-z0-9_./?&=@%-])(?:" +
        @"(?<label>api[ _-]?(?:key|token|密钥)|access[ _-]?token|密钥|秘钥|令牌|bearer|token|cdk(?:ey)?|兑换码|激活码|序列号)" +
        @"[""'\s]*(?:是|为|is\b)?[\s:：=""'“]*(?<value>[a-z0-9_-][a-z0-9_.~+/-]{6,510}[a-z0-9_~-]={0,2})|" +
        @"(?<key>(?:sk-|rk-|gh[pousr]_|github_pat_|AIza|xox[baprs]-)[a-z0-9_-]{14,500})|" +
        @"(?<cdk>[a-z0-9]{4,6}(?:-[a-z0-9]{4,6}){2,5}))" +
        @"(?=$|[\s,，;；。！!？）)】\]""'”]|[.](?=\s|$)|…|\.{3})");
    static readonly Regex Bare = Rule(@"\A[a-z0-9_-]{12,256}={0,2}\z");
    static readonly Regex ChatCode = Rule(
        @"\A(?:给你|发你|转给你|发给你|码是|码|收到的|收到的是|你的码|给你的码)?[：:\s]*([0-9０-９]{4,8})[。！!\s]*(?:/[\s]*)?\z");
    internal static (string Text, string? Value, string Kind) Inspect(string text)
    {
        var candidates = new HashSet<(string Code,string Kind)>();
        try {
            string masked = Keys.Replace(text, m => {
                var value = m.Groups["value"];
                if (!value.Success) value = m.Groups["key"].Success ? m.Groups["key"] : m.Groups["cdk"];
                string token = value.Value;
                bool cdk = m.Groups["cdk"].Success || m.Groups["label"].Value.ToLowerInvariant()
                    is "cdk" or "cdkey" or "兑换码" or "激活码" or "序列号";
                if (m.Groups["cdk"].Success && (!token.Any(char.IsAsciiDigit) || !token.Any(char.IsAsciiLetter)))
                    return m.Value;
                if (!cdk && token.Length < 12) return m.Value;
                candidates.Add((token, cdk ? "兑换码" : "密钥"));
                return cdk ? m.Value : m.Value[..(value.Index - m.Index)] + Mask(token);
            });
            if (candidates.Count > 0) {
                if (candidates.Count != 1 || Truncated(text)) return (masked, null, "候选");
                var item = candidates.Single();
                return (masked, item.Code, item.Kind);
            }
            // Standalone opaque strings with no label. Exclude plain numbers, prose and URLs.
            string bare = text.Trim();
            if (Bare.IsMatch(bare) && bare.Any(char.IsAsciiLetter) && bare.Any(char.IsAsciiDigit)) {
                if (bare.Length >= 24 && bare.Distinct().Count() >= 10)
                    return (Mask(bare), bare, "密钥");
                if (bare.Length <= 23 && bare.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
                    return (text, bare, "兑换码");
            }
            var digits = ChatCode.Match(bare);
            if (digits.Success) {
                var code = digits.Groups[1].Value.Normalize(NormalizationForm.FormKC);
                if (!(code.Length == 4 && int.Parse(code) is >= 1900 and <= 2099))
                    return (text, code, "验证码");
            }
        } catch (RegexMatchTimeoutException) { return (text,null,""); }
        return (text, null, "");
    }

    static bool Truncated(string text) => Encoding.UTF8.GetByteCount(text) >= 1021 ||
        text.Contains('\uFFFD') || text.EndsWith('…') || text.EndsWith("...", StringComparison.Ordinal);
    internal static string Mask(string key) => "•••• " + key[^4..];
    internal static string Display(string bundle, string text) =>
        Protocol.IsWeChat(bundle) ? Inspect(text).Text : text;
}
