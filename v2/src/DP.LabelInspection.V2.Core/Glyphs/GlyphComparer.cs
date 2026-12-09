using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>
/// 单字比对：实际字符块缩放到参考尺寸 → ±2px 配准 → 同一阈值二值化 → 边缘 1px 容差带外的缺墨/多墨面积 / 参考墨迹面积。
/// 字符身份来自识别结果（或无识别时的固定期望值），身份与外观比对相互独立。
/// </summary>
public sealed class GlyphComparer
{
    private readonly GradingProfile _p;

    public GlyphComparer(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>兼容入口：按行切字、配对后比对（不输出逐字结果）。</summary>
    public QualityMetric Compare(GrayImage image, IReadOnlyList<ImageRect> lines, IReadOnlyList<string> lineTexts, GlyphLibrary library, List<Finding> findings)
    {
        if (lineTexts.Count != lines.Count)
        {
            findings.Add(new Finding("glyph_segmentation_mismatch", EVerdict.Fail, $"文字 {lineTexts.Count} 行与检测到的 {lines.Count} 行不一致，单字比对未完成"));
            return new QualityMetric("glyph_difference", "单字比对", 0, 0) { Note = "比对未完成（行数不一致）" };
        }

        List<LineLayout> layout = CharacterAligner.Build(image, lines, lineTexts, library);
        foreach (LineLayout l in layout)
        {
            foreach (AlignedUnit u in l.Units.Where(u => u.Op != EAlignOp.Match))
            {
                findings.Add(new Finding("glyph_segmentation_mismatch", EVerdict.Fail, "字符块与字符数不一致（粘连/断裂/多印/漏印）", u.Rect.IsEmpty ? null : u.Rect));
            }
        }

        return Compare(layout, library, findings, null);
    }

    /// <summary>
    /// 对配对成功（一字一块）的字逐个与字库比对。粘连、断笔、漏印、多印由调用方按配对结果处理，这里不重复报告。
    /// <paramref name="perChar"/> 不为 null 时按块位置回填差异、缺墨/多墨比例与缺陷类型。
    /// </summary>
    public QualityMetric Compare(IReadOnlyList<LineLayout> layout, GlyphLibrary library, List<Finding> findings, Func<ImageRect, CharacterResult?>? perChar)
    {
        double worst = 0;
        string worstChar = "";
        int compared = 0;
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var decoded = new Dictionary<string, GrayImage>(StringComparer.Ordinal);
        int index = 0;
        foreach (LineLayout line in layout)
        {
            foreach (AlignedUnit u in line.Units)
            {
                if (u.Op != EAlignOp.Match || u.Chars.Length != 1 || u.Blocks.Length != 1)
                {
                    index += u.Chars.Length;
                    continue;
                }

                string id = line.Ids[u.Chars[0]];
                int position = ++index;
                GlyphReference? reference = library.Find(id);
                if (reference == null)
                {
                    missing.Add(id);
                    continue;
                }

                if (!decoded.TryGetValue(id, out GrayImage? refImg))
                {
                    refImg = ImageOps.DecodeReference(reference.Image);
                    decoded[id] = refImg;
                }

                (ImageRect rect, GrayImage patch) = line.Blocks[u.Blocks[0]];
                GlyphMeasure gm = Measure(patch, refImg);
                compared++;
                if (gm.Difference > worst)
                {
                    worst = gm.Difference;
                    worstChar = id;
                }

                ECharDefect kind = gm.Kind;
                if (perChar?.Invoke(rect) is CharacterResult cr)
                {
                    cr.Char = id;
                    cr.Difference = Math.Round(gm.Difference, 3);
                    cr.MissingInk = Math.Round(gm.Missing, 3);
                    cr.ExtraInk = Math.Round(gm.Extra, 3);
                    cr.GlyphDefect = kind;
                }

                if (_p.GlyphDifference.Discrete(gm.Difference) <= 1)
                {
                    findings.Add(new Finding("glyph_defect", EVerdict.Fail, $"第 {position} 字“{id}”{CharacterResult.DefectText(kind)}：与字库差异 {gm.Difference:P0}（缺墨 {gm.Missing:P0}，多墨 {gm.Extra:P0}）", rect));
                }
            }
        }

        if (missing.Count > 0)
        {
            findings.Add(new Finding("glyph_reference_missing", EVerdict.Fail, $"字库 {library.Name} r{library.Revision} 缺少字符：{string.Join(" ", missing)}"));
            return new QualityMetric("glyph_difference", "单字比对", Math.Round(worst, 3), 0) { Note = "字库缺字，比对未完成" };
        }

        if (compared == 0)
        {
            return new QualityMetric("glyph_difference", "单字比对", 0, 0) { Note = "没有可比对的字（全部粘连/断裂/漏印）" };
        }

        return new QualityMetric("glyph_difference", "单字差异(最差)", Math.Round(worst, 3), _p.GlyphDifference.Continuous(worst))
        {
            Note = worstChar.Length > 0 ? $"最差字“{worstChar}”，字库 {library.Name} r{library.Revision}" : $"字库 {library.Name} r{library.Revision}",
        };
    }

    /// <summary>
    /// 第二识别方法：每个已配对的字和字库里所有字逐一比对（与识别引擎完全独立的模板法），
    /// 填写 <see cref="CharacterResult.TemplateChar"/>、<see cref="CharacterResult.ConfusionGap"/>、<see cref="CharacterResult.ConfusableWith"/>。
    /// 返回与当前字符身份不一致（模板认成别的字，且明显更像）的字。
    /// </summary>
    public static List<(int Position, string Assigned, string Template, ImageRect Rect)> CrossCheck(IReadOnlyList<LineLayout> layout, GlyphLibrary library, Func<ImageRect, CharacterResult?> perChar)
    {
        var refs = new List<(string Id, GrayImage Img)>();
        foreach (GlyphReference g in library.Glyphs)
        {
            if (!string.IsNullOrEmpty(g.Char) && !string.IsNullOrEmpty(g.Image) && refs.TrueForAll(r => r.Id != g.Char))
            {
                refs.Add((g.Char, ImageOps.DecodeReference(g.Image)));
            }
        }

        var disagreements = new List<(int, string, string, ImageRect)>();
        if (refs.Count < 2)
        {
            return disagreements;
        }

        int index = 0;
        foreach (LineLayout line in layout)
        {
            foreach (AlignedUnit u in line.Units)
            {
                if (u.Op != EAlignOp.Match || u.Chars.Length != 1 || u.Blocks.Length != 1)
                {
                    index += u.Chars.Length;
                    continue;
                }

                string id = line.Ids[u.Chars[0]];
                int position = ++index;
                (ImageRect rect, GrayImage patch) = line.Blocks[u.Blocks[0]];
                if (perChar(rect) is not CharacterResult cr)
                {
                    continue;
                }

                // 宽高比差很多的字（“1” 和 “W”）不用比，缩放后差异无意义且费时。
                double aspect = patch.Width / (double)Math.Max(1, patch.Height);
                var scores = refs
                    .Where(r => Math.Abs(Math.Log(aspect / (r.Img.Width / (double)Math.Max(1, r.Img.Height)))) < 0.9 || r.Id == id)
                    .Select(r => (r.Id, Diff: Measure(patch, r.Img).Difference))
                    .OrderBy(x => x.Diff)
                    .ToList();
                if (scores.Count == 0)
                {
                    continue;
                }

                var best = scores[0];
                cr.TemplateChar = best.Id;
                double own = scores.FirstOrDefault(x => x.Id == id).Diff;
                var other = scores.FirstOrDefault(x => x.Id != id);
                if (scores.Any(x => x.Id == id) && other.Id != null)
                {
                    cr.ConfusionGap = Math.Round(other.Diff - own, 3);
                    cr.ConfusableWith = other.Id;
                }

                // 明显更像另一个字（差异小 30% 以上）才算不一致，避免两者都差时来回摇摆。
                if (best.Id != id && (!scores.Any(x => x.Id == id) || best.Diff < own * 0.7))
                {
                    disagreements.Add((position, id, best.Id, rect));
                }
            }
        }

        return disagreements;
    }

    /// <summary>差异比 = 容差带外（缺墨+多墨）像素 / 参考墨迹像素。</summary>
    public static double Difference(GrayImage actual, GrayImage reference, out ImageRect worstBlob)
    {
        worstBlob = default;
        return Measure(actual, reference).Difference;
    }

    /// <summary>单字与参考的比对结果：总差异、缺墨与多墨（都相对参考墨迹面积），以及据此判断的缺陷类型。</summary>
    public readonly record struct GlyphMeasure(double Difference, double Missing, double Extra, int ActualParts, int ReferenceParts)
    {
        /// <summary>缺墨为主且比参考多出断口 → 断笔；缺墨为主 → 缺损；多墨为主 → 污点/多墨。</summary>
        public ECharDefect Kind
        {
            get
            {
                if (Difference <= 0)
                {
                    return ECharDefect.None;
                }

                if (Missing >= Extra)
                {
                    return ActualParts > ReferenceParts ? ECharDefect.Broken : ECharDefect.MissingInk;
                }

                return ECharDefect.ExtraInk;
            }
        }
    }

    public static GlyphMeasure Measure(GrayImage actual, GrayImage reference)
    {
        GrayImage scaled = actual.Width == reference.Width && actual.Height == reference.Height ? actual : actual.Resize(reference.Width, reference.Height);
        int t = Thresholding.Otsu(Thresholding.Histogram(reference));
        BinaryMask refInk = Thresholding.Global(reference, t);
        int refCount = Math.Max(1, refInk.Count());
        BinaryMask refCore = Morphology.Erode(refInk, 3, 3);
        BinaryMask refHalo = Morphology.Dilate(refInk, 3, 3);

        // 在 ±2px 内取差异最小的对齐（扩边后平移）。
        int pad = 2;
        int best = int.MaxValue;
        int bestMissing = 0;
        int bestExtra = 0;
        for (int dy = -pad; dy <= pad; dy++)
        {
            for (int dx = -pad; dx <= pad; dx++)
            {
                int miss = 0;
                int extra = 0;
                for (int y = 0; y < reference.Height; y++)
                {
                    for (int x = 0; x < reference.Width; x++)
                    {
                        int sx = x + dx;
                        int sy = y + dy;
                        bool act = sx >= 0 && sy >= 0 && sx < scaled.Width && sy < scaled.Height && scaled[sx, sy] <= t;
                        int i = y * reference.Width + x;
                        if (refCore.Data[i] && !act)
                        {
                            miss++;
                        }
                        else if (act && !refHalo.Data[i])
                        {
                            extra++;
                        }
                    }
                }

                if (miss + extra < best)
                {
                    best = miss + extra;
                    bestMissing = miss;
                    bestExtra = extra;
                }
            }
        }

        int refParts = Parts(refInk);
        int actParts = Parts(Thresholding.Global(scaled, t));
        return new GlyphMeasure((double)best / refCount, (double)bestMissing / refCount, (double)bestExtra / refCount, actParts, refParts);
    }

    /// <summary>墨迹连通块数（忽略小于墨迹 2% 的碎点）。</summary>
    private static int Parts(BinaryMask ink)
    {
        List<Blob> blobs = ConnectedComponents.Find(ink, 1);
        int total = blobs.Sum(b => b.Area);
        return blobs.Count(b => b.Area >= Math.Max(2, total * 0.02));
    }

    /// <summary>从良品图采集单字参考：按行切字，与给定文字（不含空白）按顺序配对；数量不一致时抛出异常。</summary>
    public static List<GlyphReference> Capture(GrayImage image, IReadOnlyList<ImageRect> lines, string text, string? source = null)
    {
        var chars = new List<(ImageRect rect, GrayImage patch)>();
        foreach (ImageRect l in lines)
        {
            chars.AddRange(GlyphSegmenter.Segment(image, l));
        }

        List<string> ids = GlyphSegmenter.TextElements(text);
        if (chars.Count != ids.Count)
        {
            throw new InvalidOperationException($"切出 {chars.Count} 个字符块，但文字“{text}”有 {ids.Count} 个字符；请调整区域或文字后重试");
        }

        var result = new Dictionary<string, GlyphReference>(StringComparer.Ordinal);
        for (int i = 0; i < ids.Count; i++)
        {
            if (!result.ContainsKey(ids[i]))
            {
                result[ids[i]] = new GlyphReference { Char = ids[i], Image = ImageOps.EncodeReference(chars[i].patch), Source = source };
            }
        }

        return result.Values.ToList();
    }

    /// <summary>按区域采集（与检测时相同的切行方式），用于界面“采集字库”。</summary>
    public static List<GlyphReference> CaptureZone(GrayImage image, ImageRect zoneRect, bool multiLine, string text, string? source = null)
    {
        ImageRect rect = zoneRect.ClampTo(image.Width, image.Height);
        List<ImageRect> lines = Inspection.TextLineSplitter.Split(image, rect, multiLine);
        return Capture(image, lines, text.Replace("\r", "").Replace("\n", ""), source);
    }
}
