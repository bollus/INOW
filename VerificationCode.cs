using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Inow;

// Local-only recognition. The caller has already applied privacy settings and removed URLs.
internal static class VerificationCode
{
    static Regex Rule(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(60));

    // Match a whole token, not a slice of a longer number. Grouping stays inside a single field.
    static readonly Regex Candidate = Rule(@"(?<![a-z0-9])(?:" +
        @"[0-9]{3}[ -][0-9]{3}|[0-9]{4}[ -][0-9]{4}|[0-9]{2}(?: [0-9]{2}){2,3}|" +
        @"[0-9](?: [0-9]){3,7}|[a-z0-9]{4,8})(?![a-z0-9])");
    const string Label = @"(?:验证码|驗證碼|校验码|校驗碼|动态(?:验证)?码|动态(?:口令|密码)|動態密碼|临时密码|安全码|安全碼|确认码|認證碼|认证码|登录码|登入碼|授权码|一次性(?:密码|口令|密碼)|登录验证|身份验证|短信验证|二次验证|" +
        @"(?<![a-z])(?:otp|passcode|one[ -]?time (?:password|passcode)|(?:verification|security|login|authentication|confirmation|access|sign[ -]?in|one[ -]?time|verify|your) code)(?![a-z]))";
    const string Gap = @"[\s:：=【】\[\]()（）""“”'，,·#-]*";
    static readonly Regex Before = Rule(@"(?:" + Label + @"|\bcode\b)" + Gap +
        @"(?:(?:是|为|為|is\b|如下|为您生成)" + Gap + @")?(?:G-)?\z");
    static readonly Regex After = Rule(@"\A" + Gap +
        @"(?:(?:(?:是|为|為|用于|用於|is\b|as\b)\s*|(?=您的|你的|your\b))(?:您|你|your\b)?的?\s*(?:[a-z0-9_.-]+ +){0,3}[\p{IsCJKUnifiedIdeographs}]{0,8})?(?:" + Label + @"|\bcode\b)");
    static readonly Regex Named = Rule(Label);
    static readonly Regex UseBefore = Rule(@"(?:请输入|請輸入|输入|请使用|凭此码|填入|填写|\b(?:enter|use|type|input)\b)" + Gap + @"\z");
    static readonly Regex Purpose = Rule(@"登录|登陆|登入|注册|註冊|身份验证|验证身份|验证手机|绑定|找回密码|重置密码|修改密码|完成验证|验证登录|二次验证|" +
        @"\b(?:log[ -]?in|sign[ -]?in|verify|authenticate|reset your password|activate|two[ -]factor|2fa|mfa)\b");
    static readonly Regex UseAfter = Rule(@"\A" + Gap + @"(?:即可|以|来|用于|用於|请用于|供您|请在.{1,10}内|to |for )?(?:完成|进行|本次|您的)?(?:登录|登陆|注册|验证|登入|绑定|重置密码|sign[ -]?in|log[ -]?in|verify|authenticate)");
    static readonly Regex Expiry = Rule(@"(?:[0-9一二三五十两]{1,3}\s*(?:分钟|分鐘|分|秒|小时)(?:内|內|后)?(?:有效|失效|过期|完成|使用)|有效期(?:为|仅)?\s*[0-9]|" +
        @"\b(?:expires?|valid|use within)\b.{0,16}\b(?:min(?:ute)?s?|sec(?:ond)?s?|hours?)\b)");
    static readonly Regex Secret = Rule(@"(?:勿|不要|不可|不能|严禁|切忌|切莫|禁止|请勿).{0,10}(?:泄露|泄漏|透露|告知|分享|转发|提供|告诉|外泄|轉發)|" +
        @"\b(?:do not|don't|don’t|never)\s+(?:share|give|tell|disclose)\b");
    static readonly Regex DomainBound = Rule(@"(?:^|\s)@(?:[a-z0-9-]+\.)+[a-z]{2,}\s+#\z");

    // Reject local context belonging to a different identifier, even in an authentication SMS.
    static readonly Regex OtherBefore = Rule(@"(?:尾号|尾数|末四位|后四位|卡号|账号|帐号|手机|电话|客服|热线|工号|订单|运单|快递|取件|取货|提货|取餐|取票|邮编|编号|流水|单号|交易号|金额|余额|积分|优惠|折扣|邀请码|兑换|房间号|会议号|工单|业务编号|参考号|" +
        @"\b(?:order|phone|card|ending|account|amount|balance|invoice|tracking|ticket|reference|ref|zip|postal|promo|discount|coupon|pickup|booking|support|call|price|usd|cny|rmb)\b)" +
        @"(?:号码|号|码|编码|编号|代码|代码为|为|是|为您|的|末| in| id| no\.?| number| code| is){0,3}[\s:：#*=\[【-]*\z|[¥￥$€£+]\s*\z|[0-9][./:-]\s*\z|[0-9] +\z");
    static readonly Regex OtherAfter = Rule(@"\A(?:[./:-][0-9]|,[0-9]{3}(?![0-9])| +[0-9]{3,}|\s*(?:元|块|美元|人民币|积分|年|月|日|秒|分钟|小時|小时|%|折|笔|件|次|尾号|的(?:卡|账户|账号)|usd\b|cny\b|minutes?\b|seconds?\b)|…|\.{3}|\uFFFD|@)");
    static readonly Regex Unrelated = Rule(@"取件码|取货码|取餐码|提货码|提取码|优惠码|兑换码|邀请码|快递柜|抵扣券|\b(?:promo|discount|coupon|pickup|postal|zip|gift) code\b");
    static readonly Regex TimeOrUnit = Rule(@"^[0-9]+(?:mins?|secs?|hours?|days?|usd|rmb|cny|gb|mb|km|kg|am|pm)$");
    static readonly Regex Advisory = Rule(@"^\s*(?:】|\])?\s*(?:温馨)?(?:提醒|提示|通知|告知)(?:您|你|:)|^\s*(?:是|为)(?:客服|热线|反诈|服务电话)");
    static readonly Regex Alternatives = Rule(@"^\s*(?:或(?:者)?|和|及|、|,|/|\bor\b|\band\b)\s*([a-z0-9]{4,8})(?![a-z0-9])");
    static readonly Regex Signature = Rule(@"^\s*(?:【[^】\n]{1,22}】|\[[^\]\n]{1,22}\])\s*$");

    static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char c in text) {
            if (c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF' or '\u2060') continue;
            if (c is >= '！' and <= '～') result.Append((char)(c - 0xFEE0));
            else if (c is '‐' or '‑' or '–' or '−') result.Append('-');
            else if (char.IsWhiteSpace(c) && c != '\n') result.Append(' ');
            else result.Append(c);
        }
        return result.ToString().Trim();
    }

    enum Evidence { None, Implicit, Purpose, Explicit }

    // Map the recognized code back to one whole, unambiguous span in the original message.
    // If invisible characters changed positions, prefer a separate action over a wrong replacement.
    internal static string? OriginalToken(string text, string code)
    {
        var raw = text.Trim();
        var normalized = Normalize(raw);
        if (raw.Length != normalized.Length || raw.Length > 8192) return null;
        string? token = null;
        try {
            foreach (Match match in Candidate.Matches(normalized)) {
                if (match.Value.Replace(" ", "").Replace("-", "") != code) continue;
                if (token != null) return null;
                token = raw.Substring(match.Index, match.Length);
            }
        } catch (RegexMatchTimeoutException) { return null; }
        return token;
    }

    internal static string? Find(string title, string subtitle, string message, bool messagesApp)
    {
        title = Normalize(title);
        string body = (Normalize(subtitle) + "\n" + Normalize(message)).Trim();
        // Messages titles are senders. For mail, a subject can contain the code or explain the body.
        if (messagesApp || title.All(c => !char.IsLetter(c))) title = "";
        string text = title.Length == 0 ? body : title + "\n" + body;
        int bodyStart = text.Length - body.Length;
        var scores = new Dictionary<string, Evidence>(StringComparer.Ordinal);
        foreach (Match match in Candidate.Matches(text)) {
            string code = match.Value.Replace(" ", "").Replace("-", "");
            if (!code.Any(char.IsAsciiDigit) || TimeOrUnit.IsMatch(code)) continue;
            int start = match.Index, end = start + match.Length;
            string left = text[Math.Max(0, start - 72)..start];
            string right = text[end..Math.Min(end + 72, text.Length)];
            if (OtherBefore.IsMatch(left) || OtherAfter.IsMatch(right) || Advisory.IsMatch(right)) continue;
            bool numeric = code.All(char.IsAsciiDigit);
            bool standalone = messagesApp && (start == bodyStart ||
                (start - bodyStart is > 0 and < 32 && Signature.IsMatch(left)));
            var evidence = Score(left, right, numeric, standalone, code.Length);
            if (evidence == Evidence.None) continue;
            var alternative = Alternatives.Match(right);
            if (alternative.Success && alternative.Groups[1].Value != code && !TimeOrUnit.IsMatch(alternative.Groups[1].Value) &&
                alternative.Groups[1].Value.Any(char.IsAsciiDigit) &&
                !OtherAfter.IsMatch(right[alternative.Length..])) return null;
            if (evidence > scores.GetValueOrDefault(code)) scores[code] = evidence;
        }
        if (scores.Count == 1) return scores.Keys.Single();
        // A direct label can beat a weak guess. Never choose between two independently plausible codes.
        var strong = scores.Where(kv => kv.Value >= Evidence.Purpose).ToArray();
        return strong.Length == 1 && strong[0].Value == Evidence.Explicit ? strong[0].Key : null;
    }

    static Evidence Score(string left, string right, bool numeric, bool standalone, int length)
    {
        if (Before.IsMatch(left) || DomainBound.IsMatch(left)) return Evidence.Explicit;
        string context = left + " # " + right;
        if (After.IsMatch(right) && !Unrelated.IsMatch(right)) return Evidence.Explicit;
        if (Unrelated.IsMatch(context)) return Evidence.None;
        bool secret = Secret.IsMatch(context), expires = Expiry.IsMatch(context);
        bool purpose = Purpose.IsMatch(context), named = Named.IsMatch(context);
        if (UseAfter.IsMatch(right) || (UseBefore.IsMatch(left) && (purpose || named || expires || secret)))
            return Evidence.Purpose;
        if (!numeric) return Evidence.None;
        if ((secret || expires) && (purpose || named || (secret && expires))) return Evidence.Purpose;
        if (standalone && (secret || expires || (right.Trim(' ', '.', '。').Length == 0 &&
            (length == 6 || left.Length > 0)))) return Evidence.Implicit;
        return Evidence.None;
    }
}

