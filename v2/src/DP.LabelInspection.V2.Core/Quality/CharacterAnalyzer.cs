using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 逐字结果汇总：把字符身份配对结果（粘连/断笔/漏印/多印）并入逐字测量值，再按各项参数给每个字定等级和主要缺陷。
/// 单字等级取各项中最差的一项（与区域综合等级规则一致）。
/// </summary>
public sealed class CharacterAnalyzer
{
    private readonly GradingProfile _p;

    public CharacterAnalyzer(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>
    /// 按配对结果更新逐字列表并报告结构缺陷，返回结构缺陷数（不含多印）。
    /// <c>confidences</c> 与全部字符身份一一对应（数量不符时传 null）；<c>structureVerdict</c> 是粘连/断笔/漏印的判定
    /// （身份来自固定期望值时按策略，来自识别结果时为复核）。
    /// </summary>
    public int ApplyLayout(IReadOnlyList<LineLayout> layout, List<CharacterResult> chars, IReadOnlyList<double>? confidences, EVerdict structureVerdict, List<Finding> findings, EVerdict extraVerdict = EVerdict.Review)
    {
        var byRect = new Dictionary<(int Line, ImageRect Rect), CharacterResult>();
        foreach (CharacterResult c in chars)
        {
            byRect.TryAdd((c.Line, c.Rect), c);
            c.Confidence = null;
        }

        int defects = 0;
        int position = 0;
        foreach (LineLayout line in layout)
        {
            foreach (AlignedUnit u in line.Units)
            {
                string ids = string.Concat(u.Chars.Select(j => line.Ids[j]));
                int first = position + 1;
                position += u.Chars.Length;
                string where = u.Chars.Length > 1 ? $"第 {first}–{position} 字" : u.Chars.Length == 1 ? $"第 {first} 字" : $"第 {line.Line + 1} 行";
                List<CharacterResult> own = u.Blocks.Select(b => Get(byRect, chars, line.Line, line.Blocks[b].Rect)).ToList();
                CharacterResult target = own.Count > 0 ? Merge(own, chars) : AddMissing(chars, line.Line, u.Rect);
                target.Char = u.Chars.Length > 0 ? ids : null;
                if (confidences != null && u.Op == EAlignOp.Match && u.Chars.Length == 1 && first - 1 < confidences.Count)
                {
                    target.Confidence = Math.Round(confidences[first - 1], 3);
                }

                switch (u.Op)
                {
                    case EAlignOp.Touching:
                        target.Structure = ECharDefect.Touching;
                        double junction = u.Blocks.Length == 1 ? JunctionStrength(line.Blocks[u.Blocks[0]].Patch, u.Chars.Length, line.DotKernel) : 1;
                        if (junction < WeakJunction)
                        {
                            // 连接处只有浅灰：真正的墨桥是实墨，模糊/拖影只会把字间空隙压成浅灰。按成像问题处理，不计入结构缺陷。
                            findings.Add(new Finding("text_touching", EVerdict.Review, $"{where}“{ids}”连在一起，但连接处只有浅灰（深度 {junction:P0}），多半是图像模糊/拖影造成，请复核成像", u.Rect));
                            break;
                        }

                        findings.Add(new Finding("text_touching", structureVerdict, $"{where}“{ids}”粘连成一块", u.Rect));
                        defects++;
                        break;
                    case EAlignOp.Broken:
                        target.Structure = ECharDefect.Broken;
                        findings.Add(new Finding("text_broken", structureVerdict, $"{where}“{ids}”断成 {u.Blocks.Length} 块（断笔）", u.Rect));
                        defects++;
                        break;
                    case EAlignOp.Missing:
                        target.Structure = ECharDefect.Missing;
                        findings.Add(new Finding("text_missing_char", structureVerdict, $"{where}“{ids}”漏印", u.Rect));
                        defects++;
                        break;
                    case EAlignOp.Extra:
                        target.Structure = ECharDefect.Extra;
                        findings.Add(new Finding("text_extra_mark", extraVerdict, $"{where}有一个不属于任何字的墨块（多印/污点）", u.Rect));
                        break;
                }
            }
        }

        Reindex(chars);
        return defects;
    }

    private static CharacterResult Get(Dictionary<(int, ImageRect), CharacterResult> byRect, List<CharacterResult> chars, int line, ImageRect rect)
    {
        if (byRect.TryGetValue((line, rect), out CharacterResult? c))
        {
            return c;
        }

        // 评分时当作杂点的小块（例如标点）：补一条逐字结果。
        c = new CharacterResult { Line = line, Rect = rect };
        chars.Add(c);
        byRect[(line, rect)] = c;
        return c;
    }

    /// <summary>几块合成一个字（断笔或本来就分几块的字）：外接框合并，测量值取最差。</summary>
    private static CharacterResult Merge(List<CharacterResult> parts, List<CharacterResult> chars)
    {
        CharacterResult t = parts[0];
        foreach (CharacterResult p in parts.Skip(1))
        {
            t.Rect = t.Rect.Union(p.Rect);
            t.VoidRatio = Max(t.VoidRatio, p.VoidRatio);
            t.Sharpness = t.Sharpness.HasValue && p.Sharpness.HasValue ? Math.Min(t.Sharpness.Value, p.Sharpness.Value) : t.Sharpness ?? p.Sharpness;
            t.StrokeDeviation = MaxAbs(t.StrokeDeviation, p.StrokeDeviation);
            chars.Remove(p);
        }

        return t;
    }

    private static CharacterResult AddMissing(List<CharacterResult> chars, int line, ImageRect rect)
    {
        var c = new CharacterResult { Line = line, Rect = rect };
        chars.Add(c);
        return c;
    }

    private static double? Max(double? a, double? b)
    {
        return a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : a ?? b;
    }

    private static double? MaxAbs(double? a, double? b)
    {
        return a.HasValue && b.HasValue ? (Math.Abs(a.Value) >= Math.Abs(b.Value) ? a : b) : a ?? b;
    }

    private static void Reindex(List<CharacterResult> chars)
    {
        List<CharacterResult> sorted = chars.OrderBy(c => c.Line).ThenBy(c => c.Rect.X).ToList();
        chars.Clear();
        chars.AddRange(sorted);
        for (int i = 0; i < chars.Count; i++)
        {
            chars[i].Index = i;
        }
    }

    /// <summary>给每个字定等级、主要缺陷和说明。低于 B 才标出缺陷类型。</summary>
    public void Grade(List<CharacterResult> chars)
    {
        foreach (CharacterResult c in chars)
        {
            var parts = new List<(double grade, ECharDefect defect, string detail)>();
            if (c.Structure != ECharDefect.None)
            {
                parts.Add((0, c.Structure, CharacterResult.DefectText(c.Structure)));
            }

            if (c.VoidRatio is double v)
            {
                parts.Add((_p.TextVoidRatio.Continuous(v), ECharDefect.Void, $"空洞 {v:P1}"));
            }

            if (c.Sharpness is double s)
            {
                parts.Add((_p.TextEdgeSharpness.Continuous(s), ECharDefect.Blur, $"边缘锐度 {s:F2}"));
            }

            if (c.StrokeDeviation is double d)
            {
                // 偏细（墨淡）按阈值评；偏粗（洇墨）同一字体里本来就有粗细差异（例如中文笔画多少），阈值放宽一倍。
                GradeThresholds t = _p.TextCharStroke;
                double g = d < 0 ? t.Continuous(-d) : new GradeThresholds(t.A * 2, t.B * 2, t.C * 2, t.D * 2, false).Continuous(d);
                parts.Add((g, ECharDefect.StrokeWidth, d >= 0 ? $"笔画偏粗 {d:P0}" : $"笔画偏细 {-d:P0}"));
            }

            if (c.Difference is double diff)
            {
                ECharDefect kind = c.GlyphDefect == ECharDefect.None ? ECharDefect.MissingInk : c.GlyphDefect;
                parts.Add((_p.GlyphDifference.Continuous(diff), kind, $"与字库差异 {diff:P0}（缺墨 {c.MissingInk ?? 0:P0}，多墨 {c.ExtraInk ?? 0:P0}）"));
            }

            if (c.Confidence is double conf)
            {
                parts.Add((_p.TextConfidence.Continuous(conf), ECharDefect.LowConfidence, $"识别置信度 {conf:F2}"));
            }

            if (parts.Count == 0)
            {
                c.Grade = 0;
                c.Defect = ECharDefect.None;
                c.Detail = "无测量值";
                continue;
            }

            (double grade, ECharDefect defect, string detail) worst = parts.OrderBy(p => p.grade).First();
            c.Grade = Math.Round(worst.grade, 2);
            c.Defect = worst.grade < 2.5 ? worst.defect : ECharDefect.None;
            c.Detail = worst.grade < 2.5 ? worst.detail : null;
        }
    }

    /// <summary>连接处深度低于此值（相对于实墨）视为成像造成的假粘连。</summary>
    public const double WeakJunction = 0.6;

    /// <summary>
    /// 粘连块里相邻字之间最弱的连接深度：在每个预计分界位置附近找“最暗像素最浅”的一列，
    /// 返回 (纸色 − 该列最暗) / (纸色 − 墨色) 的最小值。实墨桥接近 1，模糊造成的连接明显小于 1。
    /// </summary>
    internal static double JunctionStrength(GrayImage patch, int chars, int dotKernel = 1)
    {
        if (chars < 2 || patch.Width < 4)
        {
            return 1;
        }

        if (dotKernel > 1)
        {
            // 点阵字的点与点之间本来就有空隙：先按连点尺寸做灰度最小值滤波（与切字时的连点一致）再找连接处。
            patch = MinFilter(patch, dotKernel);
        }

        int[] hist = Thresholding.Histogram(patch);
        double ink = Thresholding.Percentile(hist, 0.05);
        double paper = Thresholding.Percentile(hist, 0.95);
        if (paper - ink < 10)
        {
            return 1;
        }

        double weakest = 1;
        double cw = patch.Width / (double)chars;
        for (int b = 1; b < chars; b++)
        {
            int from = Math.Max(1, (int)(b * cw - 0.3 * cw));
            int to = Math.Min(patch.Width - 2, (int)(b * cw + 0.3 * cw));
            double lightest = double.MinValue;
            for (int x = from; x <= to; x++)
            {
                int darkest = 255;
                for (int y = 0; y < patch.Height; y++)
                {
                    darkest = Math.Min(darkest, patch[x, y]);
                }

                lightest = Math.Max(lightest, darkest);
            }

            if (lightest > double.MinValue)
            {
                weakest = Math.Min(weakest, Math.Clamp((paper - lightest) / (paper - ink), 0, 1));
            }
        }

        return weakest;
    }

    private static GrayImage MinFilter(GrayImage src, int k)
    {
        int before = k / 2;
        int after = k - 1 - before;
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                int m = 255;
                for (int dy = -before; dy <= after; dy++)
                {
                    for (int dx = -before; dx <= after; dx++)
                    {
                        m = Math.Min(m, src.GetClamped(x + dx, y + dy));
                    }
                }

                dst[x, y] = (byte)m;
            }
        }

        return dst;
    }
}
