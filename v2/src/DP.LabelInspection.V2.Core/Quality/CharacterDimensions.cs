using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 字符质量多维度分析：把每个字从九个角度分别打分，回答“差在哪儿”而不只是“差多少”。
/// <list type="bullet">
/// <item>反差：字与周围纸面的反射率差（ISO/IEC 30116 的 PCS 思路，逐字算）。</item>
/// <item>墨色均匀：笔画内部的灰度起伏（色带褶皱、墨量不均、局部褪色）。</item>
/// <item>笔画粗细：相对全区的笔画宽度（墨淡变细、洇墨变粗）。</item>
/// <item>边缘：锐度（模糊/拖墨）与毛刺（锯齿、毛边）取较差者。</item>
/// <item>完整：空洞、缺墨、断笔、漏印。</item>
/// <item>洁净：多墨、污点、粘连、多印。</item>
/// <item>形状：有字库时与字库比对（相当于 30116 的 CEV 最佳拟合）；没有字库时比同一个字多次出现的一致性。</item>
/// <item>位置与大小：字高、基线（跳字、走纸抖动）。</item>
/// <item>可识别性：识别置信度——识别方面，与印刷质量分开汇总。</item>
/// </list>
/// 维度只用通用规则（不依赖字体、现场），测不到的维度留空，不猜。
/// </summary>
public sealed class CharacterDimensions
{
    public const string Contrast = "contrast";
    public const string InkUniformity = "ink_uniformity";
    public const string Stroke = "stroke";
    public const string Edge = "edge";
    public const string Integrity = "integrity";
    public const string Cleanliness = "cleanliness";
    public const string Shape = "shape";
    public const string Position = "position";
    public const string Readability = "readability";

    public static IReadOnlyList<(string Key, string Name)> All { get; } = new[]
    {
        (Contrast, "反差"),
        (InkUniformity, "墨色均匀"),
        (Stroke, "笔画粗细"),
        (Edge, "边缘"),
        (Integrity, "完整"),
        (Cleanliness, "洁净"),
        (Shape, "形状"),
        (Position, "位置与大小"),
        (Readability, "可识别性"),
    };

    private readonly GradingProfile _p;

    public CharacterDimensions(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>
    /// 逐字填写 <see cref="CharacterResult.Dimensions"/> 并返回区域汇总。
    /// <paramref name="identityKnown"/>：字符身份是否可靠（来自固定期望值或可靠识别），决定结构类维度和同字比较能否评。
    /// </summary>
    public List<DimensionSummary> Analyze(GrayImage image, List<CharacterResult> chars, bool identityKnown, bool hasLibrary)
    {
        var measured = new Dictionary<CharacterResult, ImageMeasure>();
        foreach (CharacterResult c in chars)
        {
            c.Dimensions.Clear();
            if (c.Structure != ECharDefect.Missing && c.Rect.Width >= 2 && c.Rect.Height >= 3)
            {
                ImageMeasure? m = Measure(image, c.Rect);
                if (m != null)
                {
                    measured[c] = m;
                }
            }
        }

        // 同一个字出现 ≥3 次：笔画、尺寸、形状都和“同字中位/多数”比，字形本身的差异（1 比 8 细、i 比 W 窄）就不再干扰。
        List<List<CharacterResult>> groups = identityKnown ? SameCharGroups(chars, measured) : new();
        Dictionary<CharacterResult, double> sameShape = hasLibrary ? new() : SameCharDifferences(image, groups, measured);
        Dictionary<CharacterResult, double> sameStroke = SameCharStroke(groups, measured);
        Dictionary<CharacterResult, double> pinholes = Pinholes(groups, measured);
        Dictionary<CharacterResult, (double Dev, bool Width)> sameSize = SameCharSize(groups, measured);
        Dictionary<CharacterResult, (double? Height, double? Baseline)> position = identityKnown ? Positions(chars, measured) : new();

        // 锐度相对全区中位：整张图模糊时所有字一起变钝（成像），单个字明显比别的字钝才是拖墨/虚印。
        double[] sharps = chars.Where(c => c.Sharpness.HasValue).Select(c => c.Sharpness!.Value).ToArray();
        double sharpMedian = sharps.Length >= 5 ? ImageOps.Median(sharps) : 0;

        // 毛刺同理按“超出全区中位”评：小字号、噪声、过曝会让所有字的轮廓一起变毛（成像/分辨率），单字明显更毛才是印刷毛边。
        double[] roughs = measured.Values.Where(m => m.Roughness.HasValue).Select(m => m.Roughness!.Value).ToArray();
        double roughMedian = roughs.Length >= 5 ? ImageOps.Median(roughs) : 0;

        foreach (CharacterResult c in chars)
        {
            measured.TryGetValue(c, out ImageMeasure? m);
            if (m != null)
            {
                c.Dimensions.Add(Score(Contrast, m.Pcs, _p.TextPrintContrast.Continuous(m.Pcs), $"PCS {m.Pcs:F2}（局部纸面与最深墨色）"));
                if (m.Uniformity is double u)
                {
                    c.Dimensions.Add(Score(InkUniformity, u, _p.TextInkUniformity.Continuous(u), $"笔画内灰度起伏 {u:P0}（相对反差）"));
                }
            }

            if (sameStroke.TryGetValue(c, out double ss))
            {
                c.Dimensions.Add(Score(Stroke, ss, _p.TextSameCharStroke.Continuous(Math.Abs(ss)), (ss >= 0 ? $"比同字偏粗 {ss:P0}" : $"比同字偏细 {-ss:P0}")));
            }
            else if (c.StrokeDeviation is double d)
            {
                GradeThresholds t = _p.TextCharStroke;
                double g = d < 0 ? t.Continuous(-d) : new GradeThresholds(t.A * 2, t.B * 2, t.C * 2, t.D * 2, false).Continuous(d);
                c.Dimensions.Add(Score(Stroke, d, g, d >= 0 ? $"比全区偏粗 {d:P0}" : $"比全区偏细 {-d:P0}"));
            }

            // 边缘：绝对锐度、相对全区锐度、毛刺，取最差。
            var edge = new List<(double g, double v, string note)>();
            if (c.Sharpness is double sh)
            {
                edge.Add((_p.TextEdgeSharpness.Continuous(sh), sh, $"锐度 {sh:F2}"));
                if (sharpMedian > 0)
                {
                    double rel = sh / sharpMedian;
                    edge.Add((_p.TextRelativeSharpness.Continuous(rel), rel, $"锐度为全区中位的 {rel:P0}"));
                }
            }

            if (m?.Roughness is double r)
            {
                double excess = Math.Max(0, r - roughMedian);
                edge.Add((_p.TextEdgeRoughness.Continuous(excess), excess, $"毛刺 {r:P0}（边缘偏离/笔画宽，全区中位 {roughMedian:P0}）"));
            }

            if (edge.Count > 0)
            {
                var w = edge.OrderBy(x => x.g).First();
                c.Dimensions.Add(Score(Edge, w.v, w.g, string.Join("，", edge.Select(x => x.note))));
            }

            // 完整：针孔（笔画芯里的亮点）、空洞、缺墨（字库）、断笔/漏印（结构）。
            var integrity = new List<(double g, string note)>();
            if (c.VoidRatio is double v)
            {
                integrity.Add((_p.TextVoidRatio.Continuous(v), $"空洞 {v:P1}"));
            }

            if (pinholes.TryGetValue(c, out double ph))
            {
                integrity.Add((_p.TextVoidRatio.Continuous(ph), $"针孔 {ph:P1}（同字其他次出现没有的孔）"));
            }

            if (c.MissingInk is double mi)
            {
                integrity.Add((_p.GlyphDifference.Continuous(mi), $"比字库缺墨 {mi:P0}"));
            }

            if (identityKnown && c.Structure is ECharDefect.Broken or ECharDefect.Missing)
            {
                integrity.Add((0, CharacterResult.DefectText(c.Structure)));
            }

            if (integrity.Count > 0)
            {
                var w = integrity.OrderBy(x => x.g).First();
                c.Dimensions.Add(Score(Integrity, null, w.g, w.note));
            }

            // 洁净：多墨（字库）、粘连/多印（结构）。身份不可靠时结构不评。
            var clean = new List<(double g, string note)>();
            if (c.ExtraInk is double ei)
            {
                clean.Add((_p.GlyphDifference.Continuous(ei), $"比字库多墨 {ei:P0}"));
            }

            if (identityKnown)
            {
                clean.Add(c.Structure is ECharDefect.Touching or ECharDefect.Extra ? (0, CharacterResult.DefectText(c.Structure)) : (4, "无粘连/多印"));
            }

            if (clean.Count > 0)
            {
                var w = clean.OrderBy(x => x.g).First();
                c.Dimensions.Add(Score(Cleanliness, null, w.g, w.note));
            }

            if (c.Difference is double diff)
            {
                c.Dimensions.Add(Score(Shape, diff, _p.GlyphDifference.Continuous(diff), $"与字库差异 {diff:P0}"));
            }
            else if (sameShape.TryGetValue(c, out double sd))
            {
                c.Dimensions.Add(Score(Shape, sd, _p.TextSameCharDifference.Continuous(sd), $"与同字多数形状差异 {sd:P0}"));
            }

            // 位置与大小：字高、基线、与同字比的宽/高，取最差。
            var pos = new List<(double g, double v, string note)>();
            if (position.TryGetValue(c, out var pp))
            {
                if (pp.Height is double h)
                {
                    pos.Add((_p.TextHeightDeviation.Continuous(h), h, $"字高偏差 {h:P0}"));
                }

                if (pp.Baseline is double b)
                {
                    pos.Add((_p.TextBaselineOffset.Continuous(b), b, $"基线偏移 {b:P0}字高"));
                }
            }

            if (sameSize.TryGetValue(c, out var sz))
            {
                pos.Add((_p.TextSameCharSize.Continuous(sz.Dev), sz.Dev, $"比同字{(sz.Width ? "宽度" : "高度")}偏差 {sz.Dev:P0}"));
            }

            if (pos.Count > 0)
            {
                var w = pos.OrderBy(x => x.g).First();
                c.Dimensions.Add(Score(Position, w.v, w.g, string.Join("，", pos.Select(x => x.note))));
            }

            // 可识别性（识别方面）：识别置信度，以及有字库时的易混余量（离“像另一个字”还有多远），取较差者。
            var read = new List<(double g, double? v, string note)>();
            if (c.ReadGrade is double rg)
            {
                read.Add((rg, c.Confidence, $"识别置信度 {c.Confidence:F2}"));
            }

            if (c.ConfusionGap is double gap)
            {
                read.Add((_p.TextConfusionGap.Continuous(gap), gap, $"易混余量 {gap:P0}（最像“{c.ConfusableWith}”）"));
            }

            if (read.Count > 0)
            {
                var w = read.OrderBy(x => x.g).First();
                c.Dimensions.Add(Score(Readability, w.v, w.g, string.Join("，", read.Select(x => x.note)) + "（识别方面，不计入印刷等级）"));
            }
        }

        return Summarize(chars);
    }

    private static DimensionScore Score(string key, double? value, double grade, string note)
    {
        return new DimensionScore
        {
            Key = key,
            Name = All.First(a => a.Key == key).Name,
            Value = value.HasValue ? Math.Round(value.Value, 4) : null,
            Grade = Math.Round(Math.Clamp(grade, 0, 4), 2),
            Note = note,
        };
    }

    private static List<DimensionSummary> Summarize(List<CharacterResult> chars)
    {
        var list = new List<DimensionSummary>();
        foreach ((string key, string name) in All)
        {
            var scored = chars.SelectMany(c => c.Dimensions.Where(d => d.Key == key).Select(d => (c, d))).ToList();
            if (scored.Count == 0)
            {
                continue;
            }

            var worst = scored.OrderBy(x => x.d.Grade).First();
            list.Add(new DimensionSummary
            {
                Key = key,
                Name = name,
                Aspect = key == Readability ? EFindingAspect.Recognition : EFindingAspect.PrintQuality,
                Measured = scored.Count,
                WorstGrade = worst.d.Grade,
                MeanGrade = Math.Round(scored.Average(x => x.d.Grade), 2),
                WorstIndex = worst.c.Index,
                WorstChar = worst.c.Char,
                Note = worst.d.Note,
            });
        }

        return list;
    }

    // ------------------------------------------------------------ 图像测量

    /// <param name="Pcs">印刷反差信号（局部纸面 vs 最深 10% 墨色）。</param>
    /// <param name="Uniformity">笔画芯灰度标准差 / 反差。</param>
    /// <param name="Roughness">边缘平均偏离平滑轮廓的像素数 / 笔画宽度。</param>
    /// <param name="Holes">墨迹里被墨完全包围的小孔（中心按墨迹外框归一化到 0–1，面积像素）。是针孔还是字本身的内腔要和同字比。</param>
    /// <param name="InkCount">剔除杂点后的墨点数。</param>
    /// <param name="InkBounds">去掉字框内小杂点后的墨迹外框（图像坐标）。</param>
    /// <param name="StrokePx">笔画宽度估计 = 2 × 墨点数 / 轮廓像素数（像素）。</param>
    private sealed record ImageMeasure(double Pcs, double? Uniformity, double? Roughness, List<(double X, double Y, int Area)> Holes, int InkCount, ImageRect InkBounds, double StrokePx);

    /// <summary>
    /// 字框外扩一圈取局部阈值。字框里面积很小的墨点（纸面麻点、灰尘）先剔除，再测：
    /// 反差用最深 10% 墨色（模糊只削弱笔画边缘，笔画芯基本不变，所以比均值稳）；
    /// 墨色起伏只看 3×3 全是墨的芯；毛刺用“灰度高斯平滑后再阈值化”的轮廓做参照，细笔画不会被平滑掉。
    /// </summary>
    private ImageMeasure? Measure(GrayImage image, ImageRect rect)
    {
        int margin = Math.Max(2, rect.Height / 4);
        ImageRect area = rect.Inflate(margin, margin).ClampTo(image.Width, image.Height);
        if (area.Width < 4 || area.Height < 4)
        {
            return null;
        }

        GrayImage crop = image.Crop(area);
        int t = Thresholding.Otsu(Thresholding.Histogram(crop));
        int w = crop.Width;
        int h = crop.Height;
        int rx = rect.X - area.X;
        int ry = rect.Y - area.Y;
        var ring = new List<int>();
        var inRect = new BinaryMask(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte g = crop[x, y];
                bool inside = x >= rx && x < rx + rect.Width && y >= ry && y < ry + rect.Height;
                if (g <= t)
                {
                    inRect[x, y] = inside;
                }
                else if (!inside)
                {
                    ring.Add(g);
                }
            }
        }

        // 剔除小杂点：面积 < max(3, 4% 总墨量) 的连通域。
        List<Blob> blobs = ConnectedComponents.Find(inRect, 1, out int[] labels);
        int total = blobs.Sum(b => b.Area);
        int keepMin = Math.Max(3, (int)(0.04 * total));
        var keep = new HashSet<int>(blobs.Where(b => b.Area >= keepMin).Select(b => b.Label));
        var ink = new BinaryMask(w, h);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        var inkValues = new List<int>();
        for (int i = 0; i < labels.Length; i++)
        {
            if (labels[i] != 0 && keep.Contains(labels[i]))
            {
                ink.Data[i] = true;
                int x = i % w;
                int y = i / w;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
                inkValues.Add(crop.Pixels[i]);
            }
        }

        if (inkValues.Count < 4 || ring.Count < 4)
        {
            return null;
        }

        ring.Sort();
        inkValues.Sort();
        double paper = ring[(int)(0.75 * (ring.Count - 1))];
        double inkLow = inkValues[(int)(0.10 * (inkValues.Count - 1))];
        double rPaper = _p.Reflectance(paper);
        double pcs = rPaper <= 0 ? 0 : Math.Clamp((rPaper - _p.Reflectance(inkLow)) / rPaper, 0, 1);
        double range = Math.Max(1, paper - inkLow);

        // 墨色均匀：3×3 全是墨的笔画芯。
        BinaryMask core = Morphology.Erode(ink, 3, 3);
        var coreValues = new List<double>();
        for (int i = 0; i < core.Data.Length; i++)
        {
            if (core.Data[i])
            {
                coreValues.Add(crop.Pixels[i]);
            }
        }

        double? uniformity = null;
        if (coreValues.Count >= 12)
        {
            double mean = coreValues.Average();
            uniformity = Math.Sqrt(coreValues.Sum(v => (v - mean) * (v - mean)) / coreValues.Count) / range;
        }

        // 毛刺：墨迹与“灰度 σ1 平滑后再阈值化”的差异像素数 / 平滑轮廓长度 = 边缘平均偏离（像素），再除以笔画宽度。
        double? roughness = null;
        GrayImage smoothImg = ImageOps.GaussianBlur(crop, 1.0);
        int boundary = 0;
        int diff = 0;
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                if (x < rx || x >= rx + rect.Width || y < ry || y >= ry + rect.Height)
                {
                    continue;
                }

                int i = y * w + x;
                bool s = smoothImg.Pixels[i] <= t;
                if (s != ink.Data[i])
                {
                    diff++;
                }

                if (s && !(smoothImg.Pixels[i - 1] <= t && smoothImg.Pixels[i + 1] <= t && smoothImg.Pixels[i - w] <= t && smoothImg.Pixels[i + w] <= t))
                {
                    boundary++;
                }
            }
        }

        // 笔画宽度用平滑轮廓估计：毛刺会让原始轮廓变长、把笔画估细。
        int inkCount = inkValues.Count;
        double stroke = boundary > 0 ? 2.0 * inkCount / boundary : 0;

        // 笔画不到 3px 时 1px 的量化就占三分之一，毛刺测不准，不评。
        if (boundary >= 8 && stroke >= 3)
        {
            roughness = diff / (double)boundary / stroke;
        }

        // 小孔：不接触裁剪边界的背景连通域，面积 ≤ max(8, 笔画宽²/2)。
        var holes = new List<(double X, double Y, int Area)>();
        var bg = new BinaryMask(w, h);
        for (int i = 0; i < bg.Data.Length; i++)
        {
            bg.Data[i] = !ink.Data[i];
        }

        double maxHole = Math.Max(8, 0.5 * stroke * stroke);
        int bw = Math.Max(1, maxX - minX + 1);
        int bh = Math.Max(1, maxY - minY + 1);
        foreach (Blob hole in ConnectedComponents.Find(bg, 1))
        {
            bool touches = hole.Bounds.X == 0 || hole.Bounds.Y == 0 || hole.Bounds.Right >= w || hole.Bounds.Bottom >= h;
            if (!touches && hole.Area <= maxHole)
            {
                holes.Add(((hole.CentroidX - minX) / bw, (hole.CentroidY - minY) / bh, hole.Area));
            }
        }

        var bounds = ImageRect.FromBounds(minX + area.X, minY + area.Y, maxX + 1 + area.X, maxY + 1 + area.Y);
        return new ImageMeasure(pcs, uniformity, roughness, holes, inkCount, bounds, stroke);
    }

    // ------------------------------------------------------------ 同字比较

    private const int NormW = 16;
    private const int NormH = 24;

    private static List<List<CharacterResult>> SameCharGroups(List<CharacterResult> chars, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        return chars
            .Where(c => c.Char is { Length: 1 } && c.Structure == ECharDefect.None && measured.ContainsKey(c) && !char.IsWhiteSpace(c.Char[0]))
            .GroupBy(c => c.Char!)
            .Where(g => g.Count() >= 3)
            .Select(g => g.ToList())
            .ToList();
    }

    /// <summary>同字笔画：与同字中位笔画宽度的相对偏差，0.5px 以内的量化误差不算。</summary>
    private static Dictionary<CharacterResult, double> SameCharStroke(List<List<CharacterResult>> groups, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        var result = new Dictionary<CharacterResult, double>();
        foreach (var g in groups)
        {
            double med = ImageOps.Median(g.Select(c => measured[c].StrokePx).ToArray());
            if (med < 1.5)
            {
                continue;
            }

            foreach (CharacterResult c in g)
            {
                double d = measured[c].StrokePx - med;
                result[c] = Math.Round(Math.Sign(d) * Math.Max(0, Math.Abs(d) - 0.5) / med, 4);
            }
        }

        return result;
    }

    /// <summary>
    /// 针孔：字里被墨包围的小孔，若同字的多数其他出现在同一位置（归一化距离 0.12 内）也有孔，就是字本身的内腔（粗体 e/a/8），
    /// 否则算针孔。针孔率 = 针孔面积 / 墨点数。只有同字 ≥3 次时评（单个字分不清内腔和针孔，交给保守的空洞率）。
    /// </summary>
    private static Dictionary<CharacterResult, double> Pinholes(List<List<CharacterResult>> groups, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        var result = new Dictionary<CharacterResult, double>();
        foreach (var g in groups)
        {
            foreach (CharacterResult c in g)
            {
                ImageMeasure m = measured[c];
                int area = 0;
                foreach (var hole in m.Holes)
                {
                    int shared = g.Count(o => o != c && measured[o].Holes.Any(q => Math.Abs(q.X - hole.X) < 0.12 && Math.Abs(q.Y - hole.Y) < 0.12));
                    if (shared * 2 < g.Count - 1)
                    {
                        area += hole.Area;
                    }
                }

                result[c] = Math.Round(area / (double)Math.Max(1, m.InkCount), 4);
            }
        }

        return result;
    }

    private static Dictionary<CharacterResult, (double Dev, bool Width)> SameCharSize(List<List<CharacterResult>> groups, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        var result = new Dictionary<CharacterResult, (double, bool)>();
        foreach (var g in groups)
        {
            double mw = ImageOps.Median(g.Select(c => (double)measured[c].InkBounds.Width).ToArray());
            double mh = ImageOps.Median(g.Select(c => (double)measured[c].InkBounds.Height).ToArray());
            if (mw < 3 || mh < 4)
            {
                continue;
            }

            foreach (CharacterResult c in g)
            {
                ImageRect b = measured[c].InkBounds;
                // 1px 的量化误差不算：小字 1px 就是好几个百分点。
                double dw = Math.Max(0, Math.Abs(b.Width - mw) - 1) / mw;
                double dh = Math.Max(0, Math.Abs(b.Height - mh) - 1) / mh;
                result[c] = dw >= dh ? (Math.Round(dw, 4), true) : (Math.Round(dh, 4), false);
            }
        }

        return result;
    }

    /// <summary>
    /// 同一个字出现 ≥3 次时，逐个与多数形状（逐格多数表决）比较。容差比较：多出的墨在多数形状 1 格邻域内没有墨、
    /// 缺的墨在该字 1 格邻域内没有墨才算差异，孤立的单格差异不算——轻微倾斜、透视、量化和麻点不会被当成形状缺陷，
    /// 粗细变化交给笔画维度。差异面积比 = 差异格数 / 多数形状墨格数。
    /// </summary>
    private static Dictionary<CharacterResult, double> SameCharDifferences(GrayImage image, List<List<CharacterResult>> groups, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        var result = new Dictionary<CharacterResult, double>();
        foreach (var g in groups)
        {
            var masks = g.Where(c => c.Rect.Width >= 3 && c.Rect.Height >= 6)
                .Select(c => (c, m: Normalize(image, measured[c].InkBounds, c.Rect)))
                .Where(x => x.m != null).ToList();
            if (masks.Count < 3)
            {
                continue;
            }

            var vote = new int[NormW * NormH];
            foreach (var x in masks)
            {
                for (int i = 0; i < vote.Length; i++)
                {
                    vote[i] += x.m![i] ? 1 : 0;
                }
            }

            bool[] majority = vote.Select(v => v * 2 > masks.Count).ToArray();
            bool[] majorityNear = Dilate1(majority);
            int inkCount = Math.Max(1, majority.Count(b => b));
            foreach (var x in masks)
            {
                bool[] near = Dilate1(x.m!);
                var d = new bool[majority.Length];
                for (int i = 0; i < d.Length; i++)
                {
                    d[i] = (x.m![i] && !majorityNear[i]) || (majority[i] && !near[i]);
                }

                int count = 0;
                for (int i = 0; i < d.Length; i++)
                {
                    if (d[i] && HasNeighbour(d, i))
                    {
                        count++;
                    }
                }

                result[x.c] = Math.Round(count / (double)inkCount, 4);
            }
        }

        return result;
    }

    private static bool[] Dilate1(bool[] m)
    {
        var r = new bool[m.Length];
        for (int y = 0; y < NormH; y++)
        {
            for (int x = 0; x < NormW; x++)
            {
                bool any = false;
                for (int dy = -1; dy <= 1 && !any; dy++)
                {
                    for (int dx = -1; dx <= 1 && !any; dx++)
                    {
                        int xx = x + dx;
                        int yy = y + dy;
                        any = xx >= 0 && yy >= 0 && xx < NormW && yy < NormH && m[yy * NormW + xx];
                    }
                }

                r[y * NormW + x] = any;
            }
        }

        return r;
    }

    private static bool HasNeighbour(bool[] d, int i)
    {
        int x = i % NormW;
        int y = i / NormW;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx;
                int yy = y + dy;
                if ((dx != 0 || dy != 0) && xx >= 0 && yy >= 0 && xx < NormW && yy < NormH && d[yy * NormW + xx])
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>墨迹外框内按局部阈值二值化，缩放到固定格子（面积采样，墨点占格子一半以上记为墨）。</summary>
    private static bool[]? Normalize(GrayImage image, ImageRect inkBounds, ImageRect charRect)
    {
        ImageRect r = inkBounds.ClampTo(image.Width, image.Height);
        if (r.Width < 3 || r.Height < 6)
        {
            return null;
        }

        GrayImage crop = image.Crop(charRect.Inflate(2, 2).ClampTo(image.Width, image.Height));
        int t = Thresholding.Otsu(Thresholding.Histogram(crop));
        var cells = new bool[NormW * NormH];
        for (int cy = 0; cy < NormH; cy++)
        {
            for (int cx = 0; cx < NormW; cx++)
            {
                double x0 = r.X + cx * r.Width / (double)NormW;
                double x1 = r.X + (cx + 1) * r.Width / (double)NormW;
                double y0 = r.Y + cy * r.Height / (double)NormH;
                double y1 = r.Y + (cy + 1) * r.Height / (double)NormH;
                int n = 0;
                int dark = 0;
                for (int y = (int)Math.Floor(y0); y < Math.Max((int)Math.Floor(y0) + 1, (int)Math.Ceiling(y1)); y++)
                {
                    for (int x = (int)Math.Floor(x0); x < Math.Max((int)Math.Floor(x0) + 1, (int)Math.Ceiling(x1)); x++)
                    {
                        n++;
                        dark += image.GetClamped(x, y) <= t ? 1 : 0;
                    }
                }

                cells[cy * NormW + cx] = dark * 2 > n;
            }
        }

        return cells;
    }

    // ------------------------------------------------------------ 位置与大小

    /// <summary>不参与字高/基线的字：下伸部、尾巴超出基线的大写（Q、J）。</summary>
    private const string Descenders = "gjpqyQJ,;";

    /// <summary>
    /// 每行数字/大写字母取中位字高算字高偏差；用这些字的字底稳健拟合基线（允许整行倾斜），算基线偏移。
    /// 小写、标点、汉字高度本来就不同（“一”和“口”），不参与；汉字的大小交给同字比较。每行至少 3 个字。
    /// 用剔除杂点后的墨迹外框，纸面麻点粘进字框不会让字“变高”。
    /// </summary>
    private static Dictionary<CharacterResult, (double? Height, double? Baseline)> Positions(List<CharacterResult> chars, Dictionary<CharacterResult, ImageMeasure> measured)
    {
        var result = new Dictionary<CharacterResult, (double?, double?)>();
        foreach (var line in chars.Where(c => c.Structure == ECharDefect.None && c.Char is { Length: 1 } && IsCapLike(c.Char[0])).GroupBy(c => c.Line))
        {
            var list = line.Select(c => (c, b: measured.TryGetValue(c, out ImageMeasure? m) ? m.InkBounds : c.Rect)).ToList();
            if (list.Count < 3)
            {
                continue;
            }

            double h = ImageOps.Median(list.Select(x => (double)x.b.Height).ToArray());
            if (h < 4)
            {
                continue;
            }

            // 基线：字底 y = a + b·x，最小二乘后去掉偏离 > 0.1 字高的点再拟合一次。
            var pts = list.Select(x => (X: x.b.X + x.b.Width / 2.0, Y: (double)x.b.Bottom)).ToList();
            (double a, double k) = Ls(pts);
            var kept = pts.Where(p => Math.Abs(p.Y - (a + k * p.X)) <= 0.1 * h).ToList();
            if (kept.Count >= 3)
            {
                (a, k) = Ls(kept);
            }

            foreach (var x in list)
            {
                double heightDev = Math.Max(0, Math.Abs(x.b.Height - h) - 1) / h;
                double offset = Math.Abs(x.b.Bottom - (a + k * (x.b.X + x.b.Width / 2.0))) / h;
                result[x.c] = (Math.Round(heightDev, 4), Math.Round(offset, 4));
            }
        }

        return result;
    }

    /// <summary>数字和大写字母（除 Q、J）：字高一致、都落在基线上。</summary>
    private static bool IsCapLike(char ch)
    {
        return (char.IsDigit(ch) || (ch >= 'A' && ch <= 'Z')) && !Descenders.Contains(ch);
    }

    private static (double A, double B) Ls(List<(double X, double Y)> pts)
    {
        double mx = pts.Average(p => p.X);
        double my = pts.Average(p => p.Y);
        double sxx = pts.Sum(p => (p.X - mx) * (p.X - mx));
        double b = sxx < 1e-9 ? 0 : pts.Sum(p => (p.X - mx) * (p.Y - my)) / sxx;
        return (my - b * mx, b);
    }
}
