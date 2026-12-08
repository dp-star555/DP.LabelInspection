using System;
using System.Text;
using System.Text.RegularExpressions;
using DP.LabelInspection.V2.Data;

namespace DP.LabelInspection.V2.Binding;

/// <summary>文本比较、规范化、正则提取与相似度。</summary>
public static class TextMatching
{
    public static string Normalize(string s, EMatchMode mode)
    {
        switch (mode)
        {
            case EMatchMode.IgnoreCase:
                return s.ToUpperInvariant();
            case EMatchMode.IgnoreWhitespace:
                return RemoveWhitespace(s);
            case EMatchMode.Normalized:
                return RemoveWhitespace(FoldWidth(s)).ToUpperInvariant();
            default:
                return s;
        }
    }

    public static bool Matches(string expected, string actual, EMatchMode mode)
    {
        if (mode == EMatchMode.Contains)
        {
            return actual.Contains(expected, StringComparison.Ordinal);
        }

        return string.Equals(Normalize(expected, mode), Normalize(actual, mode), StringComparison.Ordinal);
    }

    /// <summary>0–1 相似度（1 = 规范化后完全一致）。Contains 模式取最相近子串。</summary>
    public static double Similarity(string expected, string actual, EMatchMode mode)
    {
        if (Matches(expected, actual, mode))
        {
            return 1;
        }

        if (mode == EMatchMode.Contains)
        {
            return BestSubstringSimilarity(expected, actual);
        }

        string a = Normalize(expected, mode);
        string b = Normalize(actual, mode);
        int max = Math.Max(a.Length, b.Length);
        if (max == 0)
        {
            return 1;
        }

        // 不完全一致时最高 0.99，避免与“一致”混淆。
        return Math.Min(0.99, 1 - (double)Levenshtein(a, b) / max);
    }

    /// <summary>用正则提取：取第一个捕获组，无捕获组取整体；不匹配返回 null。</summary>
    public static string? Extract(string text, string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return text;
        }

        Match m = Regex.Match(text, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200));
        if (!m.Success)
        {
            return null;
        }

        return m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
    }

    /// <summary>人读文字与码内容比较用：去掉 GS1 括号、空白与 FNC1(GS) 字符。</summary>
    public static string StripHri(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == '(' || c == ')' || c == '\u001d' || char.IsWhiteSpace(c))
            {
                continue;
            }

            sb.Append(c);
        }

        string r = sb.ToString();
        return r.StartsWith("]C1", StringComparison.Ordinal) || r.StartsWith("]Q3", StringComparison.Ordinal) || r.StartsWith("]d2", StringComparison.Ordinal)
            ? r.Substring(3)
            : r;
    }

    public static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        return prev[b.Length];
    }

    private static double BestSubstringSimilarity(string expected, string actual)
    {
        if (expected.Length == 0)
        {
            return 1;
        }

        if (actual.Length <= expected.Length)
        {
            return Math.Min(0.99, 1 - (double)Levenshtein(expected, actual) / expected.Length);
        }

        double best = 0;
        for (int i = 0; i + expected.Length <= actual.Length; i++)
        {
            string sub = actual.Substring(i, expected.Length);
            best = Math.Max(best, 1 - (double)Levenshtein(expected, sub) / expected.Length);
        }

        return Math.Min(0.99, best);
    }

    private static string RemoveWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static string FoldWidth(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == '　')
            {
                sb.Append(' ');
            }
            else if (c >= '！' && c <= '～')
            {
                sb.Append((char)(c - 0xFEE0));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
