using System;
using System.Linq;
using System.Text.RegularExpressions;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Content;

/// <summary>静态内容约束校验（期望值、正则、长度、字符集）。只在读数存在时执行。</summary>
public static class ContentVerifier
{
    public static void Verify(Zone zone, Recognition recognition, ZoneResult result)
    {
        ContentRule rule = zone.Content;
        if (rule.IsEmpty)
        {
            return;
        }

        string text = recognition.Text;
        // 读取不可靠时内容不一致只能判待复核（可能是识别错而非印错），一致则仍可确认。
        EVerdict mismatch = recognition.Reliable ? EVerdict.Fail : EVerdict.Review;
        if (!string.IsNullOrEmpty(rule.Expected) && !string.Equals(rule.Expected, text, StringComparison.Ordinal))
        {
            result.Add(new Finding("content_mismatch", mismatch, $"内容不符：期望“{rule.Expected}”，读到“{text}”", result.Rect));
        }

        if (!string.IsNullOrEmpty(rule.Pattern))
        {
            bool ok;
            try
            {
                ok = Regex.IsMatch(text, "^(?:" + rule.Pattern + ")$", RegexOptions.None, TimeSpan.FromMilliseconds(200));
            }
            catch (RegexMatchTimeoutException)
            {
                ok = false;
            }

            if (!ok)
            {
                result.Add(new Finding("content_pattern", mismatch, $"格式不符：“{text}” 不匹配 {rule.Pattern}", result.Rect));
            }
        }

        int len = new System.Globalization.StringInfo(text).LengthInTextElements;
        if (rule.MinLength > 0 && len < rule.MinLength)
        {
            result.Add(new Finding("content_length", mismatch, $"长度 {len} 小于 {rule.MinLength}", result.Rect));
        }

        if (rule.MaxLength > 0 && len > rule.MaxLength)
        {
            result.Add(new Finding("content_length", mismatch, $"长度 {len} 大于 {rule.MaxLength}", result.Rect));
        }

        if (!string.IsNullOrEmpty(rule.AllowedChars))
        {
            char[] bad = text.Where(c => c != '\n' && rule.AllowedChars.IndexOf(c) < 0).Distinct().ToArray();
            if (bad.Length > 0)
            {
                result.Add(new Finding("content_charset", mismatch, $"包含不允许的字符：{new string(bad)}", result.Rect));
            }
        }
    }
}
