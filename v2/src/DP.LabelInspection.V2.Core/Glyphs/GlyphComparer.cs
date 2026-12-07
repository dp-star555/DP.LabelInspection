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

    public QualityMetric Compare(GrayImage image, IReadOnlyList<ImageRect> lines, IReadOnlyList<string> lineTexts, GlyphLibrary library, List<Finding> findings)
    {
        var chars = new List<(ImageRect rect, GrayImage patch)>();
        var ids = new List<string>();
        bool perLine = lineTexts.Count == lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            chars.AddRange(GlyphSegmenter.Segment(image, lines[i]));
        }

        foreach (string t in lineTexts)
        {
            ids.AddRange(GlyphSegmenter.TextElements(t));
        }

        if (chars.Count != ids.Count)
        {
            findings.Add(new Finding("glyph_segmentation_mismatch", EVerdict.Fail,
                $"字符块 {chars.Count} 个与字符数 {ids.Count} 不一致，单字比对未完成（粘连/断裂/多印/漏印）"));
            return new QualityMetric("glyph_difference", "单字比对", 0, 0) { Note = "比对未完成" + (perLine ? "" : "（行数不一致）") };
        }

        double worst = 0;
        string worstChar = "";
        var missing = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < chars.Count; i++)
        {
            GlyphReference? reference = library.Find(ids[i]);
            if (reference == null)
            {
                missing.Add(ids[i]);
                continue;
            }

            GrayImage refImg = ImageOps.DecodeReference(reference.Image);
            double diff = Difference(chars[i].patch, refImg, out ImageRect defect);
            if (diff > worst)
            {
                worst = diff;
                worstChar = ids[i];
            }

            if (_p.GlyphDifference.Discrete(diff) <= 1)
            {
                ImageRect rect = chars[i].rect;
                findings.Add(new Finding("glyph_defect", EVerdict.Fail, $"第 {i + 1} 字“{ids[i]}”与字库差异 {diff:P0}", rect));
            }
        }

        if (missing.Count > 0)
        {
            findings.Add(new Finding("glyph_reference_missing", EVerdict.Fail, $"字库 {library.Name} r{library.Revision} 缺少字符：{string.Join(" ", missing)}"));
            return new QualityMetric("glyph_difference", "单字比对", Math.Round(worst, 3), 0) { Note = "字库缺字，比对未完成" };
        }

        return new QualityMetric("glyph_difference", "单字差异(最差)", Math.Round(worst, 3), _p.GlyphDifference.Continuous(worst))
        {
            Note = worstChar.Length > 0 ? $"最差字“{worstChar}”，字库 {library.Name} r{library.Revision}" : $"字库 {library.Name} r{library.Revision}",
        };
    }

    /// <summary>差异比 = 容差带外（缺墨+多墨）像素 / 参考墨迹像素。</summary>
    internal static double Difference(GrayImage actual, GrayImage reference, out ImageRect worstBlob)
    {
        worstBlob = default;
        GrayImage scaled = actual.Width == reference.Width && actual.Height == reference.Height ? actual : actual.Resize(reference.Width, reference.Height);
        int t = Thresholding.Otsu(Thresholding.Histogram(reference));
        BinaryMask refInk = Thresholding.Global(reference, t);
        int refCount = Math.Max(1, refInk.Count());
        BinaryMask refCore = Morphology.Erode(refInk, 3, 3);
        BinaryMask refHalo = Morphology.Dilate(refInk, 3, 3);

        // 在 ±2px 内取差异最小的对齐（扩边后平移）。
        int pad = 2;
        double best = double.MaxValue;
        for (int dy = -pad; dy <= pad; dy++)
        {
            for (int dx = -pad; dx <= pad; dx++)
            {
                int bad = 0;
                for (int y = 0; y < reference.Height; y++)
                {
                    for (int x = 0; x < reference.Width; x++)
                    {
                        int sx = x + dx;
                        int sy = y + dy;
                        bool act = sx >= 0 && sy >= 0 && sx < scaled.Width && sy < scaled.Height && scaled[sx, sy] <= t;
                        int i = y * reference.Width + x;
                        if ((refCore.Data[i] && !act) || (act && !refHalo.Data[i]))
                        {
                            bad++;
                        }
                    }
                }

                best = Math.Min(best, bad);
            }
        }

        return best / refCount;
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
