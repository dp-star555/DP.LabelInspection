using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 字符打印质量评分（自研，无模板）。逐行二值化 → 连通域 → 按水平重叠合并为字符，计算：
/// 反差、边缘锐度（模糊/拖墨）、笔画宽度一致性（墨淡变细/洇墨变粗）、笔画空洞率（缺墨/针孔）、
/// 杂点（飞墨）。综合等级取最差参数（与 ISO 规则一致），分数随缺陷程度连续变化。
/// 识别置信度只作参考输出，不计入印刷质量（识别与质量是两条独立的轴）。
/// </summary>
public sealed class TextPrintGrader
{
    private readonly GradingProfile _p;

    /// <summary>区域内至少这么多字才评单字笔画偏差。</summary>
    public const int MinCharsForStroke = 5;

    public TextPrintGrader(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>
    /// 已知的字符内容（固定期望值或可靠识别结果）。给出时，内容里的小标点（. : , ; - 等）
    /// 对应的小墨块不算杂点——否则冒号、句点会被当成飞墨把整区等级拉到 D。
    /// </summary>
    public string? KnownText { get; init; }

    private const string SmallMarks = ".:,;'`\"·。，、：；-_~．";

    public QualityResult Grade(GrayImage image, IReadOnlyList<ImageRect> lineRects, IReadOnlyList<double>? charConfidences, List<Finding> findings)
    {
        return Grade(image, lineRects, charConfidences, findings, null);
    }

    /// <summary><c>characters</c> 不为 null 时填入逐字测量值（位置、空洞、锐度、笔画偏差；等级由 <see cref="CharacterAnalyzer"/> 汇总）。</summary>
    public QualityResult Grade(GrayImage image, IReadOnlyList<ImageRect> lineRects, IReadOnlyList<double>? charConfidences, List<Finding> findings, List<CharacterResult>? characters)
    {
        var res = new QualityResult { Method = "字符打印质量（自研：反差/锐度/笔画/空洞/杂点）" };
        var contrasts = new List<double>();
        var sharpness = new List<double>();
        var strokes = new List<double>();
        var voids = new List<(double ratio, ImageRect rect)>();
        var spots = new List<(double ratio, ImageRect rect)>();
        var smallGroups = new List<(double ratio, ImageRect rect, bool inBand, double fill)>();
        int charCount = 0;
        var zoneChars = new List<(CharacterResult cr, double sw)>();

        for (int lineIndex = 0; lineIndex < lineRects.Count; lineIndex++)
        {
            ImageRect r = lineRects[lineIndex].ClampTo(image.Width, image.Height);
            if (r.Width < 4 || r.Height < 4)
            {
                continue;
            }

            GrayImage crop = image.Crop(r);
            BinaryMask ink = Thresholding.TextLine(crop);
            double inkMean = ImageOps.Mean(crop, ink, true);
            double bgMean = ImageOps.Mean(crop, ink, false);
            if (double.IsNaN(inkMean) || double.IsNaN(bgMean))
            {
                continue;
            }

            contrasts.Add(_p.Reflectance(bgMean) - _p.Reflectance(inkMean));
            // 点阵字：按连点后的块分字，笔画测量仍用原墨迹（CharMask 取落在字块范围内的原墨迹）。
            BinaryMask joined = DotMatrix.Join(ink, out int dotKernel);
            List<Blob> blobs = ConnectedComponents.Find(joined, 1, out _);
            if (blobs.Count == 0)
            {
                continue;
            }

            List<CharGroup> chars = GroupCharacters(blobs, r.Height);
            if (chars.Count == 0)
            {
                continue;
            }

            // 字的面积/高度参考只用主体墨块：麻点多的时候中位数会落在麻点上。
            List<CharGroup> body = MainGroups(chars, blobs);
            double medianArea = ImageOps.Median(body.Select(c => (double)c.Area).ToArray());
            double medianHeight = ImageOps.Median(body.Select(c => (double)c.Bounds.Height).ToArray());
            float[] dt = DistanceTransform.Compute(ink);
            (float[] gx, float[] gy) = Gradient.Sobel(crop);
            double contrastPx = Math.Max(1, bgMean - inkMean);

            var normal = chars.Where(c => c.Area >= medianArea * 0.12).ToList();
            int bandTop = normal.Count > 0 ? normal.Min(c => c.Bounds.Y) : 0;
            int bandBottom = normal.Count > 0 ? normal.Max(c => c.Bounds.Bottom) : crop.Height;
            foreach (CharGroup c in chars)
            {
                if (c.Area < medianArea * 0.12)
                {
                    // 远小于正常字符：视为杂点（标点等已在分组时与邻近字符分离，按面积比例评级）。
                    double ratio = c.Area / Math.Max(1, medianHeight * medianHeight);
                    bool inBand = c.Bounds.Y >= bandTop - 1 && c.Bounds.Bottom <= bandBottom + 1;
                    double fill = c.Area / (double)Math.Max(1, c.Bounds.Width * c.Bounds.Height);
                    smallGroups.Add((ratio, c.Bounds.Offset(r.X, r.Y), inBand, fill));
                    continue;
                }

                charCount++;
                BinaryMask cm = CharMask(ink, c);
                double dtSum = 0;
                int n = 0;
                double edgeSum = 0;
                int edges = 0;
                for (int y = c.Bounds.Y; y < c.Bounds.Bottom; y++)
                {
                    for (int x = c.Bounds.X; x < c.Bounds.Right; x++)
                    {
                        if (!cm[x - c.Bounds.X, y - c.Bounds.Y])
                        {
                            continue;
                        }

                        int i = y * ink.Width + x;
                        dtSum += dt[i];
                        n++;
                        bool boundary = x == 0 || y == 0 || x == ink.Width - 1 || y == ink.Height - 1
                            || !ink.Data[i - 1] || !ink.Data[i + 1] || !ink.Data[i - ink.Width] || !ink.Data[i + ink.Width];
                        if (boundary)
                        {
                            edgeSum += Math.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
                            edges++;
                        }
                    }
                }

                if (n > 0)
                {
                    strokes.Add(4.0 * dtSum / n);
                }

                if (edges > 0)
                {
                    // Sobel 对理想阶跃的响应约为 4×反差；归一化后 1 表示锐利边缘。
                    sharpness.Add(edgeSum / edges / (4 * contrastPx));
                }

                double sw = n > 0 ? 4.0 * dtSum / n : 2;
                double voidRatio = VoidRatio(cm, sw);
                voids.Add((voidRatio, c.Bounds.Offset(r.X, r.Y)));
                if (characters != null)
                {
                    var cr = new CharacterResult
                    {
                        Line = lineIndex,
                        Rect = c.Bounds.Offset(r.X, r.Y),
                        VoidRatio = Math.Round(voidRatio, 4),
                        Sharpness = edges > 0 ? Math.Round(edgeSum / edges / (4 * contrastPx), 3) : null,
                    };
                    zoneChars.Add((cr, sw));
                }
            }
        }

        // 单字笔画偏差：以全区域笔画宽度的 75 分位为基准（墨淡/断续的字往往成片出现，用中位数会把正常字误判为“偏粗”）。
        // 字太少时基准不可靠，不给偏差。
        if (characters != null && zoneChars.Count > 0)
        {
            double[] sws = zoneChars.Select(c => c.sw).OrderBy(v => v).ToArray();
            double reference = sws[(int)Math.Floor(0.75 * (sws.Length - 1))];
            foreach ((CharacterResult cr, double sw) in zoneChars)
            {
                cr.StrokeDeviation = zoneChars.Count >= MinCharsForStroke && reference > 0 ? Math.Round(sw / reference - 1, 3) : null;
                cr.Index = characters.Count;
                characters.Add(cr);
            }
        }

        if (characters != null && charConfidences != null && charConfidences.Count == characters.Count)
        {
            for (int i = 0; i < characters.Count; i++)
            {
                characters[i].Confidence = Math.Round(charConfidences[i], 3);
            }
        }

        if (charCount == 0 || contrasts.Count == 0)
        {
            findings.Add(new Finding("text_no_characters", EVerdict.Fail, "区域内没有可评分的字符"));
            res.Metrics.Add(new QualityMetric("characters", "字符数", 0, 0));
            return res;
        }

        double contrast = contrasts.Min();
        res.Metrics.Add(new QualityMetric("contrast", "字符反差", Math.Round(contrast, 1), _p.SymbolContrast.Continuous(contrast), "%"));
        double sharp = sharpness.Count > 0 ? sharpness.Average() : 0;
        res.Metrics.Add(new QualityMetric("edge_sharpness", "边缘锐度", Math.Round(sharp, 3), _p.TextEdgeSharpness.Continuous(sharp)));
        double strokeCv = strokes.Count >= 2 ? ImageOps.StdDev(strokes.ToArray()) / Math.Max(1e-6, strokes.Average()) : 0;
        res.Metrics.Add(new QualityMetric("stroke_variation", "笔画宽度变异", Math.Round(strokeCv, 3), _p.TextStrokeVariation.Continuous(strokeCv)) { Note = $"平均笔画 {strokes.DefaultIfEmpty(0).Average():F1}px" });
        (double ratio, ImageRect rect) worstVoid = voids.OrderByDescending(v => v.ratio).FirstOrDefault();
        res.Metrics.Add(new QualityMetric("void_ratio", "笔画空洞率", Math.Round(worstVoid.ratio, 3), _p.TextVoidRatio.Continuous(worstVoid.ratio)));
        // 内容里有几个小标点就豁免几个小墨块：优先豁免落在字符行带内、实心的（标点的样子），其余照常算杂点。
        int marks = KnownText?.Count(ch => SmallMarks.Contains(ch)) ?? 0;
        int exempt = 0;
        foreach (var g in smallGroups.OrderByDescending(g => g.inBand).ThenByDescending(g => g.fill))
        {
            if (exempt < marks && g.inBand)
            {
                exempt++;
                continue;
            }

            spots.Add((g.ratio, g.rect));
        }

        (double ratio, ImageRect rect) worstSpot = spots.OrderByDescending(s => s.ratio).FirstOrDefault();
        res.Metrics.Add(new QualityMetric("spots", "杂点", Math.Round(worstSpot.ratio, 4), _p.TextSpotRatio.Continuous(worstSpot.ratio)) { Note = $"{spots.Count} 处" });
        if (charConfidences != null && charConfidences.Count > 0)
        {
            double minConf = charConfidences.Min();
            // 识别指标，不计入印刷质量：质量差的字可能照样读得准，读不准也可能是字体/模型的原因。
            res.Metrics.Add(new QualityMetric("ocr_confidence", "最低字符置信度", Math.Round(minConf, 3), _p.TextConfidence.Continuous(minConf))
            {
                Informational = true,
                Note = "识别指标，不计入印刷质量等级",
            });
        }
        else
        {
            res.Metrics.Add(new QualityMetric("ocr_confidence", "识别置信度", 0, 0, "", applicable: false) { Note = "未执行识别" });
        }

        res.Metrics.Add(new QualityMetric("characters", "字符数", charCount, 4) { Informational = true });

        QualityMetric worst = res.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).First();
        res.Grade = worst.Grade;
        res.LimitingMetric = worst.Key;
        if (_p.TextVoidRatio.Discrete(worstVoid.ratio) <= 1 && worstVoid.ratio > 0)
        {
            findings.Add(new Finding("text_void", EVerdict.Review, $"字符笔画缺墨/空洞 {worstVoid.ratio:P0}", worstVoid.rect));
        }

        if (_p.TextSpotRatio.Discrete(worstSpot.ratio) <= 1 && worstSpot.ratio > 0)
        {
            findings.Add(new Finding("text_spot", EVerdict.Review, "字符区域内有明显杂点/飞墨", worstSpot.rect));
        }

        return res;
    }

    /// <summary>按水平投影重叠把连通域合并为字符（兼容 i、j、中文偏旁等多部件字符）。</summary>
    /// <summary>不是细小墨点的字块（全是细小墨点时返回全部）。</summary>
    internal static List<CharGroup> MainGroups(List<CharGroup> chars, List<Blob> blobs)
    {
        double h = Specks.ReferenceHeight(blobs);
        double lim = Math.Max(2, 0.2 * h);
        List<CharGroup> body = chars.Where(c => c.Bounds.Width >= lim || c.Bounds.Height >= lim).ToList();
        return body.Count > 0 ? body : chars;
    }

    internal static List<CharGroup> GroupCharacters(List<Blob> blobs, int lineHeight)
    {
        var groups = new List<CharGroup>();
        double refH = Specks.ReferenceHeight(blobs);
        foreach (Blob b in blobs.OrderBy(b => b.Bounds.X))
        {
            CharGroup? target = null;
            // 细小墨点只并入上下紧挨着的字（i、j 的点）或上下对齐的另一个小点（冒号的两点），离得远的麻点自成一块，不把字的外接框撑高。
            bool speck = Specks.IsSpeck(b, refH);
            foreach (CharGroup g in groups)
            {
                int overlap = Math.Min(g.Bounds.Right, b.Bounds.Right) - Math.Max(g.Bounds.X, b.Bounds.X);
                int minW = Math.Min(g.Bounds.Width, b.Bounds.Width);
                bool smallGroup = g.Bounds.Width < 0.4 * refH && g.Bounds.Height < 0.4 * refH;
                if (speck && !smallGroup)
                {
                    int vgap = Math.Max(g.Bounds.Y - b.Bounds.Bottom, b.Bounds.Y - g.Bounds.Bottom);
                    if (vgap > Math.Max(2, 0.15 * refH))
                    {
                        continue;
                    }
                }

                if (overlap > 0 && overlap >= 0.5 * minW)
                {
                    target = g;
                    break;
                }
            }

            if (target == null)
            {
                target = new CharGroup();
                groups.Add(target);
            }

            target.Blobs.Add(b);
            target.Bounds = target.Bounds.Union(b.Bounds);
            target.Area += b.Area;
        }

        return groups;
    }

    private static BinaryMask CharMask(BinaryMask ink, CharGroup c)
    {
        var m = new BinaryMask(c.Bounds.Width, c.Bounds.Height);
        // 只取属于本字符的像素（相邻字符外接框相交时不混入邻字墨迹）。
        BinaryMask crop = ink.Crop(c.Bounds);
        List<Blob> local = ConnectedComponents.Find(crop, 1, out int[] lab);
        var keep = new HashSet<int>();
        foreach (Blob lb in local)
        {
            foreach (Blob b in c.Blobs)
            {
                ImageRect shifted = b.Bounds.Offset(-c.Bounds.X, -c.Bounds.Y);
                if (shifted.Contains(lb.Bounds))
                {
                    keep.Add(lb.Label);
                    break;
                }
            }
        }

        for (int i = 0; i < lab.Length; i++)
        {
            m.Data[i] = lab[i] != 0 && keep.Contains(lab[i]);
        }

        return m;
    }

    /// <summary>
    /// 笔画空洞率：字符内部被墨迹完全包围的小背景孔（针孔/缺墨点）面积占墨迹面积的比例。
    /// 真实粗体字的内腔（e/a/8/B）可以比笔画宽度还小（实测 sw≈13px 时 “e” 内腔只有 6×3px），
    /// 所以只把面积 ≤ max(4, 0.08×笔画宽²) 的孔算作针孔；更大的缺墨交给单字字库比对或良品统计判断。
    /// </summary>
    internal static double VoidRatio(BinaryMask charMask, double strokeWidth)
    {
        int w = charMask.Width + 2;
        int h = charMask.Height + 2;
        var bg = new BinaryMask(w, h);
        int ink = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool isInk = x > 0 && y > 0 && x < w - 1 && y < h - 1 && charMask[x - 1, y - 1];
                bg[x, y] = !isInk;
                if (isInk)
                {
                    ink++;
                }
            }
        }

        if (ink == 0)
        {
            return 0;
        }

        double maxHole = Math.Max(4.0, 0.08 * strokeWidth * strokeWidth);
        int voids = 0;
        foreach (Blob hole in ConnectedComponents.Find(bg, 1))
        {
            bool touchesBorder = hole.Bounds.X == 0 || hole.Bounds.Y == 0 || hole.Bounds.Right == w || hole.Bounds.Bottom == h;
            if (!touchesBorder && hole.Area <= maxHole)
            {
                voids += hole.Area;
            }
        }

        return (double)voids / ink;
    }
}
