using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 一维码打印质量评分（ISO/IEC 15416 扫描反射率曲线法的近似实现）。
/// 在条高 10%–90% 之间取 N 条扫描线，每条计算 Rmin/Rmax、符号反差 SC、最小边缘反差 ECmin、调制比 MOD、
/// 缺陷度 Defects、可译码度近似、静区；扫描线等级取各参数最差值，综合等级为各扫描线等级平均。
/// 反射率直接取灰度/255，未做标准反射率标定——绝对值依赖光源与曝光，适合同一工位内的相对比较和趋势管控。
/// </summary>
public sealed class LinearBarcodeGrader
{
    private readonly GradingProfile _p;

    public LinearBarcodeGrader(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    public int ScanCount { get; init; } = 10;

    /// <summary>
    /// 良品上测得的标准宽高比（条码宽度 / 条高）。设置后检查横向压缩或拉伸：宽高比与拍摄距离无关，
    /// 打印走纸打滑、步进或打印头分辨率设置错误时条码横向被压缩，窄条窄空挤没，常常直接读不出。
    /// </summary>
    public double? ReferenceAspect { get; init; }

    public QualityResult Grade(
        GrayImage image,
        ImageRect symbolRect,
        bool decoded,
        EBarcodeSymbology symbology,
        bool checkQuietZone,
        List<Finding> findings
    )
    {
        var result = new QualityResult { Method = "ISO/IEC 15416 近似（扫描反射率曲线）" };
        ImageRect zone = symbolRect.ClampTo(image.Width, image.Height);
        if (zone.Width < 8 || zone.Height < 4)
        {
            findings.Add(new Finding("barcode_grade_area_too_small", EVerdict.Fail, "条码区域过小，无法评分", zone));
            return result;
        }

        bool vertical = IsVerticalBars(image.Crop(zone));
        int margin = Math.Max(20, (vertical ? zone.Width : zone.Height) / 3);
        ImageRect expanded = vertical ? zone.Inflate(margin, 0) : zone.Inflate(0, margin);
        expanded = expanded.ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(expanded);
        if (!vertical)
        {
            crop = ImageOps.Transpose(crop);
        }

        int zoneStart = vertical ? zone.X - expanded.X : zone.Y - expanded.Y;
        int zoneLen = vertical ? zone.Width : zone.Height;
        bool leftAtBorder = vertical ? expanded.X == 0 : expanded.Y == 0;
        bool rightAtBorder = vertical ? expanded.Right == image.Width : expanded.Bottom == image.Height;

        (int barTop, int barBottom) = FindBarRows(crop, zoneStart, zoneLen);
        if (barBottom - barTop < 3)
        {
            // 条空全部被填没（高度压缩/密度过高/洇墨）时区域里只剩一块实心墨迹：量出它的宽高比，
            // 有标准宽高比时照样能说出被压缩了多少。
            if (SolidBlock(crop, zoneStart, zoneLen) is (int bw0, int bh0, double fill))
            {
                // 实心墨块没有条纹，条的走向是按梯度猜的（扁块会被当成横放）：有标准宽高比时取与之更接近的方向。
                (int bw, int bh) = (bw0, bh0);
                if (ReferenceAspect is double refO && refO > 0 && bh0 > 0 && bw0 > 0
                    && Math.Abs(Math.Log(bh0 / (double)bw0 / refO)) < Math.Abs(Math.Log(bw0 / (double)bh0 / refO)))
                {
                    (bw, bh) = (bh0, bw0);
                }

                double blockAspect = bw / (double)Math.Max(1, bh);
                string why = $"区域内只剩一块实心墨迹（{bw}×{bh}px，填充 {fill:P0}），条空已全部被填没";
                result.Metrics.Add(new QualityMetric("symbol_width", "条码宽度", bw, 4, "px") { Informational = true, Note = "实心墨块宽度" });
                result.Metrics.Add(new QualityMetric("symbol_aspect", "宽高比", Math.Round(blockAspect, 4), 4) { Informational = true, Note = "实心墨块的宽/高" });
                if (ReferenceAspect is double refB && refB > 0)
                {
                    double ratio = blockAspect / refB;
                    double dev = Math.Abs(ratio - 1);
                    if (ratio < 1 && dev >= 0.05)
                    {
                        why += $"；相对标准宽高比 {refB:F3} 横向压缩 {dev:P0}";
                        result.Metrics.Add(new QualityMetric("width_deviation", "横向尺寸偏差", Math.Round(dev, 4), _p.BarcodeWidthDeviation.Continuous(dev)) { Note = $"按实心墨块测得横向压缩 {dev:P1}" });
                        findings.Add(new Finding("barcode_compressed", EVerdict.Fail, $"条码横向压缩约 {dev:P0}（按实心墨块测量，宽高比 {blockAspect:F3}，标准 {refB:F3}），检查打印机走纸/步进与打印分辨率设置", zone));
                    }
                }

                findings.Add(new Finding("barcode_structure_missing", EVerdict.Fail, why + "：常见原因是横向压缩、条码密度对打印/成像分辨率过高、洇墨，或图像严重模糊", zone));
                return result;
            }

            findings.Add(new Finding("barcode_structure_missing", EVerdict.Fail, "区域内未找到条/空结构", zone));
            return result;
        }

        foreach ((int top, int bottom, int columns) in FindLineDefects(crop, barTop, barBottom, zoneStart, zoneLen).OrderByDescending(d => d.Columns).Take(3))
        {
            ImageRect r = vertical
                ? new ImageRect(expanded.X + zoneStart, expanded.Y + top, zoneLen, bottom - top)
                : new ImageRect(expanded.X + top, expanded.Y + zoneStart, bottom - top, zoneLen);
            findings.Add(new Finding("barcode_line_defect", EVerdict.Fail, $"条码横向断线/划痕：{bottom - top} 行，{columns} 列与其余行不一致", r));
        }

        bool integerModules = symbology is EBarcodeSymbology.Code128 or EBarcodeSymbology.Code93
            or EBarcodeSymbology.Ean13 or EBarcodeSymbology.Ean8 or EBarcodeSymbology.UpcA or EBarcodeSymbology.UpcE;
        double requiredQz = symbology is EBarcodeSymbology.Ean13 or EBarcodeSymbology.Ean8
            or EBarcodeSymbology.UpcA or EBarcodeSymbology.UpcE ? 7 : 10;

        // 两遍：先用细孔径估计模块宽 X，再按 ISO 的做法用约 0.5X 的测量孔径重测，
        // 抑制纸面纹理与 JPEG 噪声对缺陷度/边缘位置的干扰（低分辨率时影响尤其大）。
        int span = barBottom - barTop;
        List<ScanMeasure> scans = Scan(crop, barTop, span, 0, zoneStart, zoneLen, integerModules, requiredQz, leftAtBorder, rightAtBorder, checkQuietZone);
        if (scans.Count > 0)
        {
            double x0 = ImageOps.Median(scans.Select(s => s.X).ToArray());
            int aperture = (int)Math.Round(x0 * 0.25);
            if (aperture >= 1)
            {
                List<ScanMeasure> rescans = Scan(crop, barTop, span, aperture, zoneStart, zoneLen, integerModules, requiredQz, leftAtBorder, rightAtBorder, checkQuietZone);
                if (rescans.Count >= scans.Count / 2)
                {
                    scans = rescans;
                }
            }
        }

        double decodeGrade = decoded ? 4 : 0;
        if (scans.Count < Math.Max(1, ScanCount / 2))
        {
            findings.Add(new Finding("barcode_structure_missing", EVerdict.Fail, $"仅 {scans.Count}/{ScanCount} 条扫描线可分析", zone));
            result.Metrics.Add(new QualityMetric("decode", "译码", decoded ? 1 : 0, decodeGrade));
            return result;
        }

        double xMedian = ImageOps.Median(scans.Select(s => s.X).ToArray());
        bool lowRes = xMedian < _p.MinModulePixels;
        foreach (ScanMeasure s in scans)
        {
            s.ScanGrade = lowRes
                ? new[] { decodeGrade, s.RminGrade, s.ScGrade, s.EcGrade, s.QzGrade ?? 4 }.Min()
                : new[] { decodeGrade, s.RminGrade, s.ScGrade, s.EcGrade, s.ModGrade, s.DefGrade, s.DecGrade ?? 4, s.QzGrade ?? 4 }.Min();
        }

        result.Grade = scans.Average(s => s.ScanGrade);
        result.Metrics.Add(new QualityMetric("decode", "译码", decoded ? 1 : 0, decodeGrade));
        AddMetric(result, scans, "symbol_contrast", "符号反差 SC", s => s.Sc, s => s.ScGrade, "%");
        AddMetric(result, scans, "rmin_rmax", "Rmin/Rmax", s => s.Rmin / Math.Max(1e-6, s.Rmax), s => s.RminGrade, "");
        AddMetric(result, scans, "edge_contrast_min", "最小边缘反差 ECmin", s => s.EcMin, s => s.EcGrade, "%");
        AddMetric(result, scans, "modulation", "调制比 MOD", s => s.Mod, s => s.ModGrade, "");
        AddMetric(result, scans, "defects", "缺陷度 Defects", s => s.Defects, s => s.DefGrade, "");
        if (integerModules)
        {
            AddMetric(result, scans, "decodability", "可译码度(近似)", s => s.Decodability ?? 0, s => s.DecGrade ?? 0, "");
        }
        else
        {
            result.Metrics.Add(new QualityMetric("decodability", "可译码度", 0, 0, "", applicable: false) { Note = "该码制宽窄比非整数模块，未实现参考译码算法" });
        }

        List<ScanMeasure> qzScans = scans.Where(s => s.QzGrade.HasValue).ToList();
        if (qzScans.Count > 0)
        {
            AddMetric(result, qzScans, "quiet_zone", $"静区(≥{requiredQz}X)", s => s.QuietZoneModules, s => s.QzGrade ?? 0, "X");
        }
        else if (checkQuietZone)
        {
            result.Metrics.Add(new QualityMetric("quiet_zone", "静区", 0, 0, "X", applicable: false) { Note = "码贴近图像边缘，无法测量" });
        }

        result.Metrics.Add(new QualityMetric("x_dimension", "模块宽 X", scans.Average(s => s.X), 4, "px") { Informational = true });
        double symbolWidth = ImageOps.Median(scans.Select(s => s.SymbolWidth).ToArray());
        double aspect = symbolWidth / Math.Max(1, barBottom - barTop);
        result.Metrics.Add(new QualityMetric("symbol_width", "条码宽度", Math.Round(symbolWidth, 1), 4, "px") { Informational = true });
        result.Metrics.Add(new QualityMetric("symbol_aspect", "宽高比", Math.Round(aspect, 4), 4) { Informational = true, Note = "条码宽度 / 条高，与拍摄距离无关；可设为标准值检查横向压缩" });
        result.Metrics.Add(new QualityMetric("narrow_element", "最窄条/空", Math.Round(scans.Average(s => s.NarrowestElement), 2), 4, "px") { Informational = true });
        if (ReferenceAspect is double refA && refA > 0 && aspect / refA > 1.5)
        {
            // 比标准宽 50% 以上不是走纸问题能造成的：多半是条区没找准（倾斜很大、码读不出时连带了旁边的墨迹），不据此判定。
            result.Metrics.Add(new QualityMetric("width_deviation", "横向尺寸偏差", Math.Round(aspect / refA - 1, 4), 0, "", applicable: false)
            {
                Note = $"宽高比 {aspect:F3} 是标准 {refA:F3} 的 {aspect / refA:F1} 倍，条区范围可能没找准，未判定",
            });
        }
        else if (ReferenceAspect is double reference2 && reference2 > 0)
        {
            double reference = reference2;
            double ratio = aspect / reference;
            double dev = Math.Abs(ratio - 1);
            double g = _p.BarcodeWidthDeviation.Continuous(dev);
            string dir = ratio < 1 ? "压缩" : "拉伸";
            result.Metrics.Add(new QualityMetric("width_deviation", "横向尺寸偏差", Math.Round(dev, 4), g)
            {
                Note = dev < 0.005 ? $"与标准宽高比 {reference:F3} 一致" : $"相对标准宽高比 {reference:F3} 横向{dir} {dev:P1}",
            });
            if (g < result.Grade)
            {
                result.Grade = g;
            }

            if (_p.BarcodeWidthDeviation.Discrete(dev) <= 1)
            {
                findings.Add(new Finding(ratio < 1 ? "barcode_compressed" : "barcode_stretched", EVerdict.Fail,
                    $"条码横向{dir} {dev:P0}（宽高比 {aspect:F3}，标准 {reference:F3}），检查打印机走纸/步进与打印分辨率设置", zone));
            }
        }
        result.Metrics.Add(new QualityMetric("print_growth", "印刷增益", scans.Average(s => s.Growth), 4, "X") { Informational = true, Note = "条宽相对理论值的扩展，正值为墨迹扩散" });
        result.Metrics.Add(new QualityMetric("scan_count", "有效扫描线", scans.Count, 4, "") { Informational = true });

        if (lowRes)
        {
            foreach (QualityMetric m in result.Metrics.Where(m => m.Key is "modulation" or "defects" or "decodability"))
            {
                m.Informational = true;
                m.Note = $"模块宽 {xMedian:F1}px < {_p.MinModulePixels:F0}px，受相机分辨率限制，仅供参考";
            }

            result.Method += $"（分辨率不足：X={xMedian:F1}px，调制比/缺陷度/可译码度不参与评级）";
        }

        QualityMetric? worst = result.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).FirstOrDefault();
        result.LimitingMetric = worst?.Key;

        if (!decoded)
        {
            findings.Add(new Finding("barcode_not_decoded", EVerdict.Fail, "条码无法译码，质量等级为 F", zone));
        }

        foreach (ScanMeasure s in qzScans)
        {
            if (s.QzGrade == 0)
            {
                findings.Add(new Finding("barcode_quiet_zone", EVerdict.Fail, $"静区不足：{s.QuietZoneModules:F1}X < {requiredQz}X", zone));
                break;
            }
        }

        return result;
    }

    private static void AddMetric(QualityResult r, List<ScanMeasure> scans, string key, string name, Func<ScanMeasure, double> value, Func<ScanMeasure, double> grade, string unit)
    {
        // 值取平均便于阅读，等级取扫描线平均（与综合等级的计算口径一致）。
        r.Metrics.Add(new QualityMetric(key, name, Math.Round(scans.Average(value), 3), scans.Average(grade), unit));
    }

    private static bool IsVerticalBars(GrayImage crop)
    {
        (float[] gx, float[] gy) = Gradient.Sobel(crop);
        double sx = 0;
        double sy = 0;
        for (int i = 0; i < gx.Length; i++)
        {
            sx += Math.Abs(gx[i]);
            sy += Math.Abs(gy[i]);
        }

        return sx >= sy;
    }

    /// <summary>区域里最大的一块深色墨迹：足够大且填得满（≥ 60%）时返回其宽、高、填充率。</summary>
    private static (int Width, int Height, double Fill)? SolidBlock(GrayImage crop, int start, int len)
    {
        int end = Math.Min(crop.Width, start + len);
        if (end - start < 8 || crop.Height < 8)
        {
            return null;
        }

        GrayImage sub = crop.Crop(new ImageRect(start, 0, end - start, crop.Height));
        int[] hist = Thresholding.Histogram(sub);
        int t = Thresholding.Otsu(hist);
        if (Thresholding.Percentile(hist, 0.95) - Thresholding.Percentile(hist, 0.05) < 30)
        {
            return null;
        }

        // 条空没填满时会剩下几段：取与最高墨块同高（≥ 60%）、且纵向重叠的所有墨块的外接框作为符号范围。
        List<Blob> blobs = ConnectedComponents.Find(Thresholding.Global(sub, t), 1);
        Blob? tall = blobs.OrderByDescending(b => b.Bounds.Height).ThenByDescending(b => b.Area).FirstOrDefault();
        if (tall == null || tall.Bounds.Height < 8)
        {
            return null;
        }

        var parts = blobs.Where(b => b.Bounds.Height >= 0.6 * tall.Bounds.Height
            && Math.Min(b.Bounds.Bottom, tall.Bounds.Bottom) - Math.Max(b.Bounds.Y, tall.Bounds.Y) >= 0.6 * tall.Bounds.Height).ToList();
        ImageRect box = parts.Select(b => b.Bounds).Aggregate((a, b) => a.Union(b));
        if (box.Width < 8)
        {
            return null;
        }

        double fill = parts.Sum(b => (double)b.Area) / (box.Width * (double)box.Height);
        return fill >= 0.6 ? (box.Width, box.Height, fill) : null;
    }

    /// <summary>找出条的上下范围：边缘跳变多的行。避免把条码下方的人读文字当成条。</summary>
    private static (int top, int bottom) FindBarRows(GrayImage crop, int start, int len)
    {
        int[] hist = Thresholding.Histogram(crop);
        int t = Thresholding.Otsu(hist);
        var transitions = new int[crop.Height];
        for (int y = 0; y < crop.Height; y++)
        {
            int n = 0;
            bool prev = crop[start, y] <= t;
            for (int x = start + 1; x < start + len && x < crop.Width; x++)
            {
                bool cur = crop[x, y] <= t;
                if (cur != prev)
                {
                    n++;
                }

                prev = cur;
            }

            transitions[y] = n;
        }

        int max = transitions.Max();
        if (max < 6)
        {
            return (0, 0);
        }

        int limit = Math.Max(6, max / 2);
        var runs = new List<(int Top, int Bottom)>();
        int runTop = -1;
        for (int y = 0; y <= crop.Height; y++)
        {
            bool on = y < crop.Height && transitions[y] >= limit;
            if (on && runTop < 0)
            {
                runTop = y;
            }
            else if (!on && runTop >= 0)
            {
                runs.Add((runTop, y));
                runTop = -1;
            }
        }

        // 条中间的横向白线/划痕会把条区切成两段：间隙短（≤ 合并后长度的 15%）的相邻段合并，白线留给断线检测。
        var merged = new List<(int Top, int Bottom)>();
        foreach ((int top, int bottom) run in runs)
        {
            if (merged.Count > 0)
            {
                (int pt, int pb) = merged[^1];
                int gap = run.top - pb;
                if (gap <= Math.Max(4, 0.15 * (run.bottom - pt)))
                {
                    merged[^1] = (pt, run.bottom);
                    continue;
                }
            }

            merged.Add(run);
        }

        (int bestTop, int bestBottom) = merged.Count == 0 ? (0, 0) : merged.OrderByDescending(m => m.Bottom - m.Top).First();
        return (bestTop, bestBottom);
    }

    /// <summary>
    /// 横向断线/划痕检测（热敏打印头坏点在梯形码上形成的白线、刮痕、横向污线）：
    /// 条码沿条方向应处处相同。以各行的中位剖面为参考，每行允许整体平移（容忍倾斜）与 ±1px 边缘抖动，
    /// 与参考偏差超过半个反差的列数达到 max(3, 5% 符号宽) 的行记为缺陷行；连续缺陷行即一条断线。
    /// ISO 15416 只取 10 条扫描线，细线很容易从扫描线之间漏过，所以单独检查每一行。
    /// </summary>
    private static List<(int Top, int Bottom, int Columns)> FindLineDefects(GrayImage crop, int barTop, int barBottom, int start, int len)
    {
        var defects = new List<(int, int, int)>();
        int end = Math.Min(crop.Width, start + len);
        int width = end - start;
        int margin = Math.Max(2, (barBottom - barTop) / 20);
        int top = barTop + margin;
        int bottom = barBottom - margin;
        if (width < 16 || bottom - top < 6)
        {
            return defects;
        }

        // 参考剖面：最多 31 行的逐列中位数。
        int samples = Math.Min(31, bottom - top);
        var reference = new double[width];
        var column = new double[samples];
        for (int x = 0; x < width; x++)
        {
            for (int k = 0; k < samples; k++)
            {
                int y = top + (int)((long)k * (bottom - top - 1) / Math.Max(1, samples - 1));
                column[k] = crop[start + x, y];
            }

            Array.Sort(column);
            reference[x] = column[samples / 2];
        }

        double[] sorted = (double[])reference.Clone();
        Array.Sort(sorted);
        double ink = sorted[(int)(0.1 * (width - 1))];
        double paper = sorted[(int)(0.9 * (width - 1))];
        double thr = 0.5 * (paper - ink);
        if (thr < 10)
        {
            return defects;
        }

        var lo = new double[width];
        var hi = new double[width];
        for (int x = 0; x < width; x++)
        {
            lo[x] = Math.Min(reference[Math.Max(0, x - 1)], Math.Min(reference[x], reference[Math.Min(width - 1, x + 1)]));
            hi[x] = Math.Max(reference[Math.Max(0, x - 1)], Math.Max(reference[x], reference[Math.Min(width - 1, x + 1)]));
        }

        // 每行允许的整体平移：约 ±5° 倾斜在条高一半处造成的位移。
        int maxShift = Math.Max(1, (int)Math.Ceiling((barBottom - barTop) * 0.045));
        int minColumns = Math.Max(3, (int)(0.05 * width));
        int runStart = -1;
        int runMax = 0;
        for (int y = top; y <= bottom; y++)
        {
            int count = int.MaxValue;
            if (y < bottom)
            {
                for (int sh = -maxShift; sh <= maxShift && count > 0; sh++)
                {
                    int c = 0;
                    for (int x = Math.Max(0, -sh); x < width && x + sh < width; x++)
                    {
                        double v = crop[start + x + sh, y];
                        if (v < lo[x] - thr || v > hi[x] + thr)
                        {
                            c++;
                        }
                    }

                    count = Math.Min(count, c);
                }
            }

            bool bad = y < bottom && count >= minColumns;
            if (bad)
            {
                if (runStart < 0)
                {
                    runStart = y;
                    runMax = 0;
                }

                runMax = Math.Max(runMax, count);
            }
            else if (runStart >= 0)
            {
                defects.Add((runStart, y, runMax));
                runStart = -1;
            }
        }

        return defects;
    }

    private List<ScanMeasure> Scan(GrayImage crop, int barTop, int span, int aperture, int zoneStart, int zoneLen, bool integerModules, double requiredQz, bool leftAtBorder, bool rightAtBorder, bool checkQuietZone)
    {
        var scans = new List<ScanMeasure>();
        for (int i = 0; i < ScanCount; i++)
        {
            int y = barTop + (int)Math.Round(span * (0.1 + 0.8 * i / Math.Max(1, ScanCount - 1)));
            double[] profile = Profile(crop, y, aperture);
            ScanMeasure? m = Analyze(profile, zoneStart, zoneLen, integerModules, requiredQz, leftAtBorder, rightAtBorder, checkQuietZone);
            if (m != null)
            {
                scans.Add(m);
            }
        }

        return scans;
    }

    /// <summary>扫描反射率曲线：以 (2r+1)×max(3, 2r+1) 的方形孔径平均（r=0 时为 3 行平均）。</summary>
    private double[] Profile(GrayImage crop, int y, int r)
    {
        int ry = Math.Max(1, r);
        var col = new double[crop.Width];
        for (int x = 0; x < crop.Width; x++)
        {
            double s = 0;
            for (int dy = -ry; dy <= ry; dy++)
            {
                s += crop.GetClamped(x, y + dy);
            }

            col[x] = s / (2 * ry + 1);
        }

        var p = new double[crop.Width];
        for (int x = 0; x < crop.Width; x++)
        {
            double s = 0;
            int n = 0;
            for (int dx = -r; dx <= r; dx++)
            {
                int xx = x + dx;
                if (xx >= 0 && xx < col.Length)
                {
                    s += col[xx];
                    n++;
                }
            }

            p[x] = _p.Reflectance(s / n);
        }

        return p;
    }

    internal ScanMeasure? Analyze(
        double[] p,
        int zoneStart,
        int zoneLen,
        bool integerModules,
        double requiredQz,
        bool leftAtBorder,
        bool rightAtBorder,
        bool checkQuietZone
    )
    {
        int zEnd = Math.Min(p.Length, zoneStart + zoneLen);
        double rmax = double.MinValue;
        double rmin = double.MaxValue;
        for (int i = zoneStart; i < zEnd; i++)
        {
            rmax = Math.Max(rmax, p[i]);
            rmin = Math.Min(rmin, p[i]);
        }

        double sc = rmax - rmin;
        if (sc < 5)
        {
            return null;
        }

        double gt = (rmax + rmin) / 2;
        int first = -1;
        int last = -1;
        for (int i = zoneStart; i < zEnd; i++)
        {
            if (p[i] < gt)
            {
                if (first < 0)
                {
                    first = i;
                }

                last = i;
            }
        }

        if (first < 0)
        {
            return null;
        }

        // 元素分段（含两端静区作为空）。
        var elements = new List<(int start, int end, bool bar)>();
        int segStart = first;
        bool segBar = true;
        for (int i = first + 1; i <= last + 1; i++)
        {
            bool bar = i <= last && p[i] < gt;
            if (i == last + 1 || bar != segBar)
            {
                elements.Add((segStart, i, segBar));
                segStart = i;
                segBar = bar;
            }
        }

        int barCount = elements.Count(e => e.bar);
        if (barCount < 3)
        {
            return null;
        }

        // 静区：从首条向左/末条向右，直到遇到墨迹或边界。
        int qzL = 0;
        for (int i = first - 1; i >= 0 && p[i] >= gt; i--)
        {
            qzL++;
        }

        int qzR = 0;
        for (int i = last + 1; i < p.Length && p[i] >= gt; i++)
        {
            qzR++;
        }

        // 亚像素边缘位置 → 元素宽度。
        var edges = new List<double> { Cross(p, first, gt) };
        for (int k = 1; k < elements.Count; k++)
        {
            edges.Add(Cross(p, elements[k].start, gt));
        }

        edges.Add(Cross(p, last + 1, gt));
        var widths = new double[elements.Count];
        for (int k = 0; k < elements.Count; k++)
        {
            widths[k] = Math.Max(0.3, edges[k + 1] - edges[k]);
        }

        double x = EstimateModule(widths);

        // 元素反射率与边缘反差。
        var refl = new List<double>();
        double leftQzR = MaxRange(p, Math.Max(0, first - Math.Max(1, qzL)), first);
        double rightQzR = MaxRange(p, last + 1, Math.Min(p.Length, last + 1 + Math.Max(1, qzR)));
        refl.Add(leftQzR);
        foreach (var e in elements)
        {
            refl.Add(e.bar ? MinRange(p, e.start, e.end) : MaxRange(p, e.start, e.end));
        }

        refl.Add(rightQzR);
        double ecMin = double.MaxValue;
        for (int k = 1; k < refl.Count; k++)
        {
            ecMin = Math.Min(ecMin, Math.Abs(refl[k] - refl[k - 1]));
        }

        // 元素内部不规则度 ERN。
        double ernMax = 0;
        foreach (var e in elements)
        {
            ernMax = Math.Max(ernMax, Ern(p, e.start, e.end, e.bar));
        }

        double mod = ecMin / sc;
        double defects = ernMax / sc;
        var m = new ScanMeasure
        {
            Rmax = rmax,
            Rmin = rmin,
            Sc = sc,
            EcMin = ecMin,
            Mod = mod,
            Defects = defects,
            X = x,
            SymbolWidth = FlatExtent(p, zoneStart, zEnd) ?? edges[^1] - edges[0],
            NarrowestElement = widths.Min(),
            RminGrade = rmin <= 0.5 * rmax ? 4 : 0,
            ScGrade = _p.SymbolContrast.Discrete(sc),
            EcGrade = ecMin >= _p.MinEdgeContrast ? 4 : 0,
            ModGrade = _p.LinearModulation.Discrete(mod),
            DefGrade = _p.LinearDefects.Discrete(defects),
        };

        double growthBar = 0;
        double growthSpace = 0;
        int nb = 0;
        int ns = 0;
        double maxDev = 0;
        for (int k = 0; k < elements.Count; k++)
        {
            double modules = widths[k] / x;
            double rounded = Math.Max(1, Math.Round(modules));
            double dev = modules - rounded;
            maxDev = Math.Max(maxDev, Math.Abs(dev));
            if (elements[k].bar)
            {
                growthBar += dev;
                nb++;
            }
            else
            {
                growthSpace += dev;
                ns++;
            }
        }

        m.Growth = ((nb > 0 ? growthBar / nb : 0) - (ns > 0 ? growthSpace / ns : 0)) / 2;

        // 增益较大时按“取整到模块”的算法会错位（条只剩 0.3X 也被算成 1X）：改用与增益无关的估计——
        // 模块宽取自相邻条+空之和（墨迹扩散不改变它），增益 =（窄条宽 − 窄空宽）/ 2，窄元素取第 10 百分位。
        if (PairGrowth(elements.Select(e => e.bar).ToArray(), widths) is double pair && Math.Abs(pair) > Math.Abs(m.Growth) && Math.Abs(pair) > 0.25)
        {
            m.Growth = pair;
        }
        if (integerModules)
        {
            // 可译码度用“相似边距离”（相邻条+空之和）判定：它与墨迹扩散无关，ISO 15416 的参考译码也基于此。
            // 局部模块宽取前后 6 个元素的平均，容忍印刷/拍摄造成的横向比例漂移。
            double maxEDev = 0;
            for (int k = 0; k + 1 < widths.Length; k++)
            {
                int a0 = Math.Max(0, k - 2);
                int a1 = Math.Min(widths.Length, a0 + 6);
                a0 = Math.Max(0, a1 - 6);
                double sum = 0;
                double mods = 0;
                for (int j = a0; j < a1; j++)
                {
                    sum += widths[j];
                    mods += Math.Max(1, Math.Round(widths[j] / x));
                }

                double xLocal = sum / Math.Max(1, mods);
                double e = (widths[k] + widths[k + 1]) / xLocal;
                maxEDev = Math.Max(maxEDev, Math.Abs(e - Math.Max(2, Math.Round(e))));
            }

            m.Decodability = Math.Clamp(1 - 2 * maxEDev, 0, 1);
            m.DecGrade = _p.LinearDecodability.Discrete(m.Decodability.Value);
        }

        double qz = Math.Min(qzL, qzR) / x;
        m.QuietZoneModules = qz;
        if (checkQuietZone)
        {
            bool leftLimited = leftAtBorder && first - qzL == 0;
            bool rightLimited = rightAtBorder && last + qzR == p.Length - 1;
            bool insufficient = qz < requiredQz;
            if (!insufficient || !(leftLimited || rightLimited))
            {
                m.QzGrade = insufficient ? 0 : 4;
            }
        }

        return m;
    }

    /// <summary>估计模块宽 X：在最窄元素附近搜索，使所有元素宽度最接近整数倍。</summary>
    /// <summary>与印刷增益无关的条宽增益估计（单位 X，正值 = 条变宽）。元素太少时为 null。</summary>
    internal static double? PairGrowth(bool[] isBar, double[] widths)
    {
        if (widths.Length < 10)
        {
            return null;
        }

        var pairs = new double[widths.Length - 1];
        for (int k = 0; k + 1 < widths.Length; k++)
        {
            pairs[k] = widths[k] + widths[k + 1];
        }

        double[] sortedPairs = pairs.OrderBy(v => v).ToArray();
        double p10 = sortedPairs[sortedPairs.Length / 10] / 2;
        double x = p10;
        double bestErr = double.MaxValue;
        for (double c = p10 * 0.7; c <= p10 * 1.3; c += p10 * 0.01)
        {
            double err = 0;
            foreach (double e in pairs)
            {
                double mm = e / c;
                double r = Math.Max(2, Math.Round(mm));
                err += (mm - r) * (mm - r);
            }

            if (err < bestErr)
            {
                bestErr = err;
                x = c;
            }
        }

        double[] bars = widths.Where((w, i) => isBar[i]).OrderBy(v => v).ToArray();
        double[] spaces = widths.Where((w, i) => !isBar[i]).OrderBy(v => v).ToArray();
        if (bars.Length < 4 || spaces.Length < 4 || x <= 0)
        {
            return null;
        }

        double nb = bars[bars.Length / 10];
        double ns = spaces[spaces.Length / 10];
        return Math.Round((nb - ns) / 2 / x, 3);
    }

    internal static double EstimateModule(double[] widths)
    {
        double[] sorted = widths.OrderBy(w => w).ToArray();
        double p10 = sorted[Math.Min(sorted.Length - 1, sorted.Length / 10)];
        double best = p10;
        double bestErr = double.MaxValue;
        for (double c = p10 * 0.6; c <= p10 * 1.4; c += p10 * 0.01)
        {
            double err = 0;
            foreach (double w in widths)
            {
                double mm = w / c;
                double r = Math.Max(1, Math.Round(mm));
                err += (mm - r) * (mm - r) + (mm < 0.6 ? 1 : 0);
            }

            if (err < bestErr)
            {
                bestErr = err;
                best = c;
            }
        }

        return best;
    }

    /// <summary>
    /// 条码总宽：先用滑动最大值（背景包络）把剖面拉平再取首末条边缘。
    /// 全局阈值在光照梯度下会把偏暗一侧的静区当成条（或把偏亮一侧的浅条漏掉），
    /// 宽度偏差直接变成"压缩/拉伸"误报；拉平后只看局部反差，与光照无关。
    /// </summary>
    internal static double? FlatExtent(double[] p, int zoneStart, int zEnd)
    {
        int len = zEnd - zoneStart;
        if (len < 16)
        {
            return null;
        }

        int w = Math.Max(8, len / 12);
        var f = new double[p.Length];
        double fmin = double.MaxValue;
        for (int i = zoneStart; i < zEnd; i++)
        {
            double env = 0;
            for (int j = Math.Max(zoneStart, i - w); j <= Math.Min(zEnd - 1, i + w); j++)
            {
                env = Math.Max(env, p[j]);
            }

            f[i] = env > 1e-6 ? p[i] / env : 1;
            fmin = Math.Min(fmin, f[i]);
        }

        if (fmin > 0.8)
        {
            return null;
        }

        double th = (1 + fmin) / 2;
        int first = -1;
        int last = -1;
        for (int i = zoneStart; i < zEnd; i++)
        {
            if (f[i] < th)
            {
                if (first < 0)
                {
                    first = i;
                }

                last = i;
            }
        }

        if (first < 0 || last <= first)
        {
            return null;
        }

        double left = first > zoneStart ? Cross(f, first, th) : first;
        double right = last + 1 < zEnd ? Cross(f, last + 1, th) : last + 1;
        return right - left;
    }

    private static double Cross(double[] p, int i, double gt)
    {
        if (i <= 0 || i >= p.Length)
        {
            return Math.Clamp(i, 0, p.Length);
        }

        double a = p[i - 1];
        double b = p[i];
        if (Math.Abs(b - a) < 1e-9)
        {
            return i;
        }

        return i - 1 + Math.Clamp((gt - a) / (b - a), 0, 1) + 0.5;
    }

    private static double MaxRange(double[] p, int s, int e)
    {
        double m = double.MinValue;
        for (int i = Math.Max(0, s); i < Math.Min(p.Length, e); i++)
        {
            m = Math.Max(m, p[i]);
        }

        return m == double.MinValue ? 0 : m;
    }

    private static double MinRange(double[] p, int s, int e)
    {
        double m = double.MaxValue;
        for (int i = Math.Max(0, s); i < Math.Min(p.Length, e); i++)
        {
            m = Math.Min(m, p[i]);
        }

        return m == double.MaxValue ? 0 : m;
    }

    /// <summary>元素反射率不规则度：去掉两侧过渡斜坡后，元素内部的最大峰谷差。</summary>
    private static double Ern(double[] p, int s, int e, bool bar)
    {
        if (e - s < 3)
        {
            return 0;
        }

        // 空：内部应为高平台；条：内部应为低平台。统一按“空”处理（条取反）。
        double Get(int i)
        {
            return bar ? -p[i] : p[i];
        }

        int a = s;
        while (a + 1 < e && Get(a + 1) >= Get(a))
        {
            a++;
        }

        int b = e - 1;
        while (b - 1 > a && Get(b - 1) >= Get(b))
        {
            b--;
        }

        if (b <= a)
        {
            return 0;
        }

        double peak = double.MinValue;
        double valley = double.MaxValue;
        for (int i = a; i <= b; i++)
        {
            peak = Math.Max(peak, Get(i));
            valley = Math.Min(valley, Get(i));
        }

        return peak - valley;
    }
}
