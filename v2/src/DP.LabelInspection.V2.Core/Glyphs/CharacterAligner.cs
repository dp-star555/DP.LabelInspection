using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>字符块与字符身份的配对方式。</summary>
public enum EAlignOp
{
    /// <summary>一个字对一个块（或一个字本来就由几块组成，例如“川”“"”）。</summary>
    Match,

    /// <summary>一个块里有几个字：粘连。</summary>
    Touching,

    /// <summary>一个字断成了几块：断笔。</summary>
    Broken,

    /// <summary>字没有对应的块：漏印。</summary>
    Missing,

    /// <summary>块没有对应的字：多印/多余墨块。</summary>
    Extra,
}

/// <summary>一组配对：若干块 ↔ 若干字（下标都是行内下标）。</summary>
public sealed class AlignedUnit
{
    public EAlignOp Op { get; init; }

    public int[] Blocks { get; init; } = Array.Empty<int>();

    public int[] Chars { get; init; } = Array.Empty<int>();

    /// <summary>漏印时推断的位置（原图坐标）；其余为块的外接框。</summary>
    public ImageRect Rect { get; init; }
}

/// <summary>一行的切字与配对结果。</summary>
public sealed class LineLayout
{
    public int Line { get; init; }

    public ImageRect Rect { get; init; }

    public List<(ImageRect Rect, GrayImage Patch)> Blocks { get; init; } = new();

    public List<string> Ids { get; init; } = new();

    public List<AlignedUnit> Units { get; init; } = new();

    /// <summary>点阵字的连点尺寸（像素）；1 表示普通字。</summary>
    public int DotKernel { get; init; } = 1;
}

/// <summary>
/// 把一行的字符块与字符身份做“带宽度代价”的序列配对，找出粘连（1 块对多字）、断笔（多块对 1 字）、
/// 漏印（字无块）和多印（块无字）。期望字宽优先来自字库参考，否则按字形类别估计（窄字 1/i/l，宽字 M/W，中日韩字近似方形）。
/// 一个字本来由几块组成时（字库参考里能数出来；没有字库时中文和符号默认允许多块）不算断笔。
/// 块数与字数相同时只有配对明显更合理才改判，避免比例字体的正常宽窄差异被误判。
/// </summary>
public static class CharacterAligner
{
    private const double TouchPenalty = 0.7;
    private const double BrokenPenalty = 0.7;
    private const double MissingCost = 1.3;
    private const double ExtraCost = 1.0;

    /// <summary>按行切字并配对。<paramref name="lineTexts"/> 的行数必须与 <paramref name="lines"/> 相同。</summary>
    public static List<LineLayout> Build(GrayImage image, IReadOnlyList<ImageRect> lines, IReadOnlyList<string> lineTexts, GlyphLibrary? library)
    {
        if (lineTexts.Count != lines.Count)
        {
            throw new ArgumentException("行数与文字行数不一致", nameof(lineTexts));
        }

        var refs = new Dictionary<string, GrayImage?>(StringComparer.Ordinal);
        var result = new List<LineLayout>();
        for (int i = 0; i < lines.Count; i++)
        {
            List<(ImageRect Rect, GrayImage Patch)> blocks = GlyphSegmenter.Segment(image, lines[i], out int dotKernel, out List<ImageRect> small);
            List<string> ids = GlyphSegmenter.TextElements(lineTexts[i]);
            List<AlignedUnit> units = Align(blocks.Select(b => b.Rect).ToList(), ids, id => Reference(library, refs, id));
            ClaimSmallMarks(units, ids, small);
            result.Add(new LineLayout { Line = i, Rect = lines[i], Blocks = blocks, Ids = ids, Units = units, DotKernel = dotKernel });
        }

        return result;
    }

    /// <summary>
    /// 小标点（. : , ; 等）墨淡/变细时只剩很小的墨块，切字时被当成噪点略过，配对就成了“漏印”。
    /// 漏印的是小标点、且它的预计位置（前后字之间）正好有这样的小墨块时，改为正常配对。
    /// </summary>
    private static void ClaimSmallMarks(List<AlignedUnit> units, List<string> ids, List<ImageRect> small)
    {
        if (small.Count == 0)
        {
            return;
        }

        var used = new HashSet<int>();
        for (int u = 0; u < units.Count; u++)
        {
            AlignedUnit unit = units[u];
            if (unit.Op != EAlignOp.Missing || unit.Chars.Length != 1 || ids[unit.Chars[0]] is not { Length: 1 } id || ".:,;'`·。，、：；".IndexOf(id[0]) < 0)
            {
                continue;
            }

            int left = units.Take(u).LastOrDefault(x => x.Blocks.Length > 0)?.Rect.Right ?? int.MinValue;
            int right = units.Skip(u + 1).FirstOrDefault(x => x.Blocks.Length > 0)?.Rect.X ?? int.MaxValue;
            var hits = Enumerable.Range(0, small.Count).Where(k => !used.Contains(k) && small[k].X >= left - 1 && small[k].Right <= right + 1).ToList();
            if (hits.Count == 0)
            {
                continue;
            }

            hits.ForEach(k => used.Add(k));
            ImageRect rect = hits.Select(k => small[k]).Aggregate((a, b) => a.Union(b));
            units[u] = new AlignedUnit { Op = EAlignOp.Match, Chars = unit.Chars, Rect = rect };
        }
    }

    private static GrayImage? Reference(GlyphLibrary? library, Dictionary<string, GrayImage?> cache, string id)
    {
        if (library == null)
        {
            return null;
        }

        if (!cache.TryGetValue(id, out GrayImage? img))
        {
            GlyphReference? r = library.Find(id);
            img = r == null ? null : ImageOps.DecodeReference(r.Image);
            cache[id] = img;
        }

        return img;
    }

    /// <summary>一行的块（按 x 排序）与字符身份配对；<c>reference</c> 给出字符身份 → 字库参考图（无字库或缺字时返回 null）。</summary>
    public static List<AlignedUnit> Align(IReadOnlyList<ImageRect> blocks, IReadOnlyList<string> ids, Func<string, GrayImage?>? reference = null)
    {
        int n = blocks.Count;
        int m = ids.Count;
        var units = new List<AlignedUnit>();
        if (n == 0 && m == 0)
        {
            return units;
        }

        double medH = n > 0 ? ImageOps.Median(blocks.Select(b => (double)b.Height).ToArray()) : 1;
        double medW = n > 0 ? ImageOps.Median(blocks.Select(b => (double)b.Width).ToArray()) : 1;
        var gaps = new List<double>();
        for (int i = 1; i < n; i++)
        {
            int g = blocks[i].X - blocks[i - 1].Right;
            if (g > 0)
            {
                gaps.Add(g);
            }
        }

        double gap = gaps.Count > 0 ? ImageOps.Median(gaps.ToArray()) : Math.Max(1, 0.15 * medH);

        // 中日韩字比数字/字母高（约 1.3 倍）：混排时块高中位数由数字决定，按它估中文字宽会偏窄，
        // 左右结构的字（批、次）的半边就会被当成整字。宽字按行内较高的块（90 分位）估计。
        double wideH = medH;
        if (n > 0)
        {
            double[] hs = blocks.Select(b => (double)b.Height).OrderBy(v => v).ToArray();
            wideH = Math.Max(medH, hs[Math.Min(hs.Length - 1, (int)(0.9 * hs.Length))]);
        }

        // 期望字宽与期望块数。
        var refImgs = ids.Select(id => reference?.Invoke(id)).ToArray();
        double refScale = 0;
        var refHeights = refImgs.Where(r => r != null).Select(r => (double)r!.Height).ToArray();
        if (refHeights.Length > 0 && n > 0)
        {
            refScale = medH / Math.Max(1, ImageOps.Median(refHeights));
        }

        // 没有字库时的单位字宽：整行跨度扣掉字距后按各字的宽度系数分摊（不受断笔、粘连、多块字影响）。
        double unit = medW;
        if (n > 0 && m > 0)
        {
            double span = blocks[n - 1].Right - blocks[0].X - (m - 1) * gap;
            double wideSum = 0;
            double factorSum = 0;
            foreach (string id in ids)
            {
                if (IsWide(id))
                {
                    wideSum += 0.9 * wideH;
                }
                else
                {
                    factorSum += PriorWidth(id, 1, 0);
                }
            }

            if (factorSum > 0)
            {
                unit = Math.Clamp((span - wideSum) / factorSum, 0.3 * medH, 1.5 * medH);
            }
        }

        var widths = new double[m];
        var parts = new int[m];
        for (int j = 0; j < m; j++)
        {
            if (refImgs[j] is GrayImage r && refScale > 0)
            {
                widths[j] = Math.Max(1, r.Width * refScale);
                parts[j] = CountParts(r);
            }
            else
            {
                widths[j] = PriorWidth(ids[j], unit, wideH);
                parts[j] = PriorParts(ids[j]);
            }
        }

        if (n == 0)
        {
            for (int j = 0; j < m; j++)
            {
                units.Add(new AlignedUnit { Op = EAlignOp.Missing, Chars = new[] { j } });
            }

            return units;
        }

        // 动态规划：cost[i, j] = 已用前 i 块、前 j 字的最小代价。
        var cost = new double[n + 1, m + 1];
        var back = new (int di, int dj, EAlignOp op)[n + 1, m + 1];
        for (int i = 0; i <= n; i++)
        {
            for (int j = 0; j <= m; j++)
            {
                cost[i, j] = double.PositiveInfinity;
            }
        }

        cost[0, 0] = 0;
        for (int i = 0; i <= n; i++)
        {
            for (int j = 0; j <= m; j++)
            {
                double c0 = cost[i, j];
                if (double.IsPositiveInfinity(c0))
                {
                    continue;
                }

                if (i < n && j < m)
                {
                    Relax(cost, back, i + 1, j + 1, c0 + LogRatio(blocks[i].Width, widths[j]), 1, 1, EAlignOp.Match);
                }

                for (int k = 2; k <= 4 && j < m && i + k <= n; k++)
                {
                    int span = blocks[i + k - 1].Right - blocks[i].X;
                    double maxGap = 0;
                    for (int t = i + 1; t < i + k; t++)
                    {
                        maxGap = Math.Max(maxGap, blocks[t].X - blocks[t - 1].Right);
                    }

                    bool normal = k <= parts[j];
                    if (!normal && !AllTall(blocks, i, k, medH))
                    {
                        continue; // 断笔的每一块都应是笔画（高度接近字高）；矮小的碎块按多印/污点处理。
                    }

                    double c = LogRatio(span, widths[j]) + (normal ? 0.05 : BrokenPenalty) + Math.Max(0, maxGap / gap - 1.5) * 0.5;
                    Relax(cost, back, i + k, j + 1, c0 + c, k, 1, normal ? EAlignOp.Match : EAlignOp.Broken);
                }

                for (int k = 2; k <= 3 && i < n && j + k <= m; k++)
                {
                    double expected = (k - 1) * gap;
                    for (int t = j; t < j + k; t++)
                    {
                        expected += widths[t];
                    }

                    Relax(cost, back, i + 1, j + k, c0 + LogRatio(blocks[i].Width, expected) + TouchPenalty, 1, k, EAlignOp.Touching);
                }

                if (j < m)
                {
                    // 前后块之间正好空出一个字的位置时，漏印的可能性大得多（否则字宽一样时漏印位置无从判断）。
                    double missing = MissingCost;
                    if (i > 0 && i < n && blocks[i].X - blocks[i - 1].Right >= widths[j] + gap)
                    {
                        missing -= 0.6;
                    }

                    Relax(cost, back, i, j + 1, c0 + missing, 0, 1, EAlignOp.Missing);
                }

                if (i < n)
                {
                    Relax(cost, back, i + 1, j, c0 + ExtraCost, 1, 0, EAlignOp.Extra);
                }
            }
        }

        bool oneToOne = false;
        if (n == m)
        {
            double plain = 0;
            for (int i = 0; i < n; i++)
            {
                plain += LogRatio(blocks[i].Width, widths[i]);
            }

            oneToOne = cost[n, m] > plain - 1.5;
        }

        if (oneToOne)
        {
            for (int i = 0; i < n; i++)
            {
                units.Add(new AlignedUnit { Op = EAlignOp.Match, Blocks = new[] { i }, Chars = new[] { i }, Rect = blocks[i] });
            }

            return units;
        }

        int bi = n;
        int bj = m;
        while (bi > 0 || bj > 0)
        {
            (int di, int dj, EAlignOp op) = back[bi, bj];
            int[] bs = Enumerable.Range(bi - di, di).ToArray();
            int[] cs = Enumerable.Range(bj - dj, dj).ToArray();
            ImageRect rect = bs.Length > 0 ? bs.Select(b => blocks[b]).Aggregate((a, b) => a.Union(b)) : default;
            units.Add(new AlignedUnit { Op = op, Blocks = bs, Chars = cs, Rect = rect });
            bi -= di;
            bj -= dj;
        }

        units.Reverse();

        // 漏印位置：放在前后块之间（行首/行尾时向外推一个字宽）。
        for (int u = 0; u < units.Count; u++)
        {
            if (units[u].Op != EAlignOp.Missing)
            {
                continue;
            }

            ImageRect? prev = units.Take(u).LastOrDefault(x => x.Blocks.Length > 0)?.Rect;
            ImageRect? next = units.Skip(u + 1).FirstOrDefault(x => x.Blocks.Length > 0)?.Rect;
            double w = widths[units[u].Chars[0]];
            int top = (int)ImageOps.Median(blocks.Select(b => (double)b.Y).ToArray());
            int x = prev is ImageRect p ? p.Right + (int)Math.Round(gap) : next is ImageRect q ? q.X - (int)Math.Round(gap + w) : 0;
            units[u] = new AlignedUnit { Op = EAlignOp.Missing, Chars = units[u].Chars, Rect = new ImageRect(x, top, Math.Max(1, (int)Math.Round(w)), (int)Math.Round(medH)) };
        }

        return units;
    }

    private static bool AllTall(IReadOnlyList<ImageRect> blocks, int start, int count, double medH)
    {
        for (int t = start; t < start + count; t++)
        {
            if (blocks[t].Height < 0.5 * medH)
            {
                return false;
            }
        }

        return true;
    }

    private static void Relax(double[,] cost, (int, int, EAlignOp)[,] back, int i, int j, double c, int di, int dj, EAlignOp op)
    {
        if (c < cost[i, j])
        {
            cost[i, j] = c;
            back[i, j] = (di, dj, op);
        }
    }

    private static double LogRatio(double actual, double expected)
    {
        return 2 * Math.Abs(Math.Log(Math.Max(1, actual) / Math.Max(1, expected)));
    }

    /// <summary>没有字库时的期望字宽：按字形类别乘本行字块宽度中位数。</summary>
    internal static double PriorWidth(string id, double medianWidth, double medianHeight)
    {
        if (IsWide(id))
        {
            return 0.9 * medianHeight;
        }

        if (id.Length != 1)
        {
            return medianWidth;
        }

        char c = id[0];
        if ("iIlj!|.,:;'`".IndexOf(c) >= 0)
        {
            return 0.45 * medianWidth;
        }

        if ("-/()[]{}\\".IndexOf(c) >= 0)
        {
            return 0.65 * medianWidth;
        }

        if ("mwMW".IndexOf(c) >= 0)
        {
            return 1.3 * medianWidth;
        }

        return medianWidth;
    }

    /// <summary>
    /// 没有字库时允许的块数：ASCII 字母数字和常见标点为 1（i、j、:、; 的点按横向重叠已并入同一块），
    /// 双引号、百分号为 2；中日韩字和其它符号最多 4（本来就可能由几块组成）。
    /// 标点若也按 4 块放行，衬线粗体里紧挨着的 “-” 会把右邻字的半边（断笔）或整个字（漏印错位）吞进来。
    /// </summary>
    internal static int PriorParts(string id)
    {
        if (id.Length == 1 && id[0] < 128)
        {
            return id[0] is '"' or '%' ? 2 : 1;
        }

        return 4;
    }

    private static bool IsWide(string id)
    {
        return id.Length > 0 && char.ConvertToUtf32(id, 0) is int cp && (cp >= 0x2E80 && cp <= 0x9FFF || cp >= 0xAC00 && cp <= 0xD7AF || cp >= 0xF900 && cp <= 0xFAFF || cp >= 0xFF00 && cp <= 0xFF60);
    }

    /// <summary>字库参考由几块组成（与检测时相同的切字规则）。</summary>
    internal static int CountParts(GrayImage reference)
    {
        int t = Thresholding.Otsu(Thresholding.Histogram(reference));
        BinaryMask ink = Thresholding.Global(reference, t);
        List<Blob> blobs = ConnectedComponents.Find(ink, 1, out _);
        if (blobs.Count == 0)
        {
            return 1;
        }

        List<CharGroup> groups = TextPrintGrader.GroupCharacters(blobs, reference.Height);
        double median = ImageOps.Median(groups.Select(g => (double)g.Area).ToArray());
        return Math.Max(1, groups.Count(g => g.Area >= median * 0.08));
    }
}
