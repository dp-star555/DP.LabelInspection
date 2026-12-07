using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 自动分区。处理顺序即冲突优先级：可译码的码 → 不可译码的一维码候选（条簇 / 条纹）→ 文字行 → 图形（含读不出的二维码结构）→ 杂墨。
/// 每一步把已认领的像素从墨迹图中清除，因此同一块墨迹只属于一个区域（条码下方的人读文字除外，
/// 它是独立的文字区，再通过 HRI 关联交叉校验）。
/// exclusions（人工区域、忽略区）内的墨迹不参与自动分区。
/// </summary>
public sealed class AutoZoner
{
    public AutoZoningResult Propose(
        GrayImage image,
        IReadOnlyList<ImageRect> exclusions,
        AutoZoningOptions options,
        InspectionEngines engines,
        CancellationToken cancellationToken,
        LabelRegion? labelRegion = null
    )
    {
        var result = new AutoZoningResult();
        var lap = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string stage)
        {
            result.Timings[stage] = Math.Round(lap.Elapsed.TotalMilliseconds, 1);
            lap.Restart();
        }

        int window = Math.Clamp(Math.Min(image.Width, image.Height) / 12, 15, 151);
        LabelRegion? paper = options.DetectLabelRegion ? labelRegion ?? LabelRegionFinder.Find(image) : null;
        result.LabelRegion = paper?.Bounds;

        // 噪声相对纸/墨反差较大（高增益相机、暗光、传感器噪声）时，局部阈值会把纸面噪点当成墨迹、把笔画打碎：
        // 只为“找墨迹”这一步做轻度平滑，读码与质量评级仍用原图。阈值按噪声/反差的相对比例，不依赖具体曝光。
        GrayImage inkSource = image;
        ImageRect inkArea = paper?.Bounds ?? image.Bounds;
        int[] inkHist = Thresholding.Histogram(image, inkArea);
        double contrast = Thresholding.Percentile(inkHist, 0.90) - Thresholding.Percentile(inkHist, 0.01);
        // 局部阈值的反差尺度随纸/墨实际反差走（淡墨、低反差打印不至于把二维码、粗字打碎）；高反差时等同经典取值。
        double dynamicRange = Math.Clamp(contrast / 2, 32, 128);
        if (options.Denoise)
        {
            double noise = ImageOps.EstimateNoise(image, inkArea);
            result.NoiseLevel = Math.Round(noise, 1);
            if (contrast > 0 && noise > 0.05 * contrast)
            {
                inkSource = ImageOps.GaussianBlur(image, noise > 0.1 * contrast ? 1.5 : 1.0);
            }
        }

        BinaryMask ink = Thresholding.Sauvola(inkSource, window, dynamicRange: dynamicRange);
        paper?.ClearOutside(ink);

        foreach (ImageRect ex in exclusions)
        {
            ink.Clear(ex.Inflate(2, 2));
        }

        var counters = new Dictionary<EZoneKind, int>();
        string NextId(EZoneKind k)
        {
            counters.TryGetValue(k, out int n);
            counters[k] = ++n;
            string tag = k switch
            {
                EZoneKind.Barcode1D => "1d",
                EZoneKind.QrCode => "qr",
                EZoneKind.DataMatrix => "dm",
                EZoneKind.Text => "text",
                EZoneKind.Graphic => "graphic",
                _ => "obj",
            };
            return $"auto-{tag}-{n}";
        }

        Zone MakeZone(EZoneKind kind, ImageRect rect)
        {
            var z = new Zone
            {
                Id = NextId(kind),
                Kind = kind,
                Rect = rect.ClampTo(image.Width, image.Height),
                Origin = EZoneOrigin.Auto,
                Tasks = kind == EZoneKind.Graphic
                    ? EZoneTasks.Grade
                    : options.GradeAutoZones ? EZoneTasks.All : EZoneTasks.Recognize,
            };
            z.Name = z.Id;
            z.Options.MinGrade = options.DefaultMinGrade;
            return z;
        }

        Mark("二值化/纸面");

        // 读到的码 → 区域（外框按墨迹收紧；同一码被白线切成两段时并回一个区域）。返回是否新增/合并了区域。
        bool Accept(BarcodeReading reading)
        {
            if (exclusions.Any(e => reading.Bounds.CoveredBy(e) > 0.5) || (paper != null && paper.Coverage(reading.Bounds) < 0.5))
            {
                return false;
            }

            EZoneKind kind = reading.Symbology.ToZoneKind();
            if (kind == EZoneKind.Auto)
            {
                kind = EZoneKind.DataMatrix;
            }

            ImageRect bounds = RefineToInk(ink, reading.Bounds, kind == EZoneKind.Barcode1D);
            if (kind == EZoneKind.Barcode1D && !BarStructure.LooksLinear(image, bounds))
            {
                // 读码器在文字行上偶然命中（常见于 UPC-E/ITF），没有条/空结构，丢弃。
                return false;
            }

            if (result.Zones.Any(z => z.Rect.IoU(bounds) > 0.5))
            {
                return false;
            }

            // 同一个一维码被横向白线/划痕切成两段时，读码器会在两段上各读出一次相同内容：并回一个区域，断线交给质量检测。
            Zone? sibling = kind == EZoneKind.Barcode1D
                ? result.Zones.FirstOrDefault(z => z.Kind == EZoneKind.Barcode1D
                    && result.Readings.TryGetValue(z.Id, out BarcodeReading? other)
                    && other.Text == reading.Text && other.Symbology == reading.Symbology
                    && AreSplitHalves(z.Rect, bounds))
                : null;
            if (sibling != null)
            {
                sibling.Rect = sibling.Rect.Union(bounds).ClampTo(image.Width, image.Height);
                ink.Clear(bounds.Inflate(1, 1));
                return true;
            }

            Zone zone = MakeZone(kind, bounds);
            zone.Options.Symbology = reading.Symbology;
            result.Zones.Add(zone);
            result.Readings[zone.Id] = reading;
            ink.Clear(bounds.Inflate(1, 1));
            return true;
        }

        // 1. 可译码的码（整图快速多码读取；个别难读的一维码由第 2 步的条簇候选精读补回）。
        if (engines.BarcodeReader != null)
        {
            // 只在纸面（外扩一圈静区）内读码：纸面外的码本来就会被丢弃，整图多码读取的耗时随面积增长。
            ImageRect readArea = paper == null
                ? image.Bounds
                : paper.Bounds.Inflate(Math.Max(16, paper.Bounds.Width / 20), Math.Max(16, paper.Bounds.Height / 20)).ClampTo(image.Width, image.Height);
            IReadOnlyList<BarcodeReading> readings = readArea == image.Bounds
                ? engines.BarcodeReader.ReadOverview(image, cancellationToken)
                : engines.BarcodeReader.ReadOverview(image.Crop(readArea), cancellationToken).Select(r => r.Offset(readArea.X, readArea.Y)).ToList();
            foreach (BarcodeReading reading in readings)
            {
                Accept(reading);
            }
        }

        // 条簇/条纹候选：先在候选附近（含静区）精读一次，读出来就按可译码的码处理。
        bool ReadCandidate(ImageRect candidate)
        {
            if (engines.BarcodeReader == null)
            {
                return false;
            }

            // 候选框常因褪色/模糊只覆盖条码的一部分：横向多留半个宽度，保证起止符与静区都在读码范围内。
            int qx = Math.Max(20, candidate.Width / 2);
            int qy = Math.Max(10, candidate.Height / 2);
            ImageRect area = candidate.Inflate(qx, qy).ClampTo(image.Width, image.Height);
            bool any = false;
            foreach (BarcodeReading reading in engines.BarcodeReader.Read(image.Crop(area), EZoneKind.Barcode1D, cancellationToken))
            {
                any |= Accept(reading.Offset(area.X, area.Y));
            }

            return any;
        }

        cancellationToken.ThrowIfCancellationRequested();

        Mark("读码");

        // 被白线切开的码，另一段可能没有单独读出（读码器对同内容去重）而作为条簇候选出现：并回已有的码区。
        bool MergeIntoSplitBarcode(ImageRect candidate)
        {
            Zone? half = result.Zones.FirstOrDefault(z => z.Kind == EZoneKind.Barcode1D && AreSplitHalves(z.Rect, candidate));
            if (half == null)
            {
                return false;
            }

            half.Rect = half.Rect.Union(candidate).ClampTo(image.Width, image.Height);
            ink.Clear(candidate.Inflate(2, 2));
            return true;
        }

        // 2. 不可译码的一维码候选。
        List<Blob> blobs = ConnectedComponents.Find(ink, Math.Max(1, options.NoiseArea));
        foreach (ImageRect bars in BarClusterFinder.Find(blobs))
        {
            if (result.Zones.Any(z => z.Rect.Intersect(bars).Area > 0))
            {
                continue;
            }

            if (MergeIntoSplitBarcode(bars) || ReadCandidate(bars))
            {
                continue;
            }

            Zone zone = MakeZone(EZoneKind.Barcode1D, bars.Inflate(2, 2));
            result.Zones.Add(zone);
            ink.Clear(zone.Rect);
        }

        // 褪色/缺墨到条已碎成点的一维码：按梯度方向一致性找条纹区。
        if (options.DetectFadedCodes)
        {
            ImageRect searchArea = paper?.Bounds ?? image.Bounds;
            foreach (ImageRect stripes in StripeRegionFinder.Find(image, searchArea))
            {
                if (result.Zones.Any(z => z.Rect.Intersect(stripes).Area > 0)
                    || exclusions.Any(e => stripes.CoveredBy(e) > 0.5)
                    || (paper != null && paper.Coverage(stripes) < 0.5))
                {
                    continue;
                }

                if (MergeIntoSplitBarcode(stripes) || ReadCandidate(stripes))
                {
                    continue;
                }

                Zone zone = MakeZone(EZoneKind.Barcode1D, stripes.Inflate(2, 2));
                result.Zones.Add(zone);
                ink.Clear(zone.Rect);
            }
        }

        blobs = ConnectedComponents.Find(ink, Math.Max(1, options.NoiseArea));
        cancellationToken.ThrowIfCancellationRequested();

        Mark("读不出的码(条簇/条纹)");

        // 3. 文字行 / 图形。
        var textHeights = blobs.Where(b => b.Bounds.Height >= options.MinTextHeight).Select(b => (double)b.Bounds.Height).ToArray();
        double charH = textHeights.Length > 0 ? ImageOps.Median(textHeights) : options.MinTextHeight;
        double medianArea = blobs.Count > 0 ? ImageOps.Median(blobs.Select(b => (double)b.Area).ToArray()) : 0;
        var claimed = new List<ImageRect>();
        if (engines.TextDetector != null)
        {
            foreach (DetectedText dt in engines.TextDetector.Detect(image, cancellationToken))
            {
                if (exclusions.Any(e => dt.Rect.CoveredBy(e) > 0.5) || result.Zones.Any(z => dt.Rect.CoveredBy(z.Rect) > 0.5))
                {
                    continue;
                }

                result.Zones.Add(MakeZone(EZoneKind.Text, dt.Rect));
                claimed.Add(dt.Rect);
            }
        }

        int gap = Math.Max(3, (int)Math.Round(charH * options.WordGapFactor));
        var smalls = new List<(ImageRect Rect, int Area)>();
        BinaryMask merged = Morphology.Dilate(ink, gap, 1);
        List<Blob> lines = ConnectedComponents.Find(merged, 1, out int[] lineLabels);
        foreach (Blob line in lines)
        {
            // 线框按原墨迹收紧（去掉膨胀带来的外扩）。
            List<Blob> members = blobs.Where(b => line.Bounds.Contains(b.Bounds) && lineLabels[(int)b.CentroidY * ink.Width + (int)b.CentroidX] == line.Label).ToList();
            if (members.Count == 0)
            {
                members = blobs.Where(b => line.Bounds.Contains(b.Bounds)).ToList();
            }

            if (members.Count == 0)
            {
                continue;
            }

            ImageRect r = members[0].Bounds;
            int area = 0;
            foreach (Blob b in members)
            {
                r = r.Union(b.Bounds);
                area += b.Area;
            }

            if (claimed.Any(c => r.CoveredBy(c) > 0.6))
            {
                continue;
            }

            bool tiny = r.Height < Math.Max(options.MinTextHeight, charH * 0.5) && r.Width < charH * 0.8;
            // 孤立的实心团块（比字矮、几乎填满外接框、长宽相近）不是字符：字母/数字要么有笔画间的空白，要么是满字高的细长笔画。
            bool blot = members.Count == 1 && r.Height < charH * 0.8 && r.Width < charH * 0.8
                && (double)area / Math.Max(1, r.Area) > 0.65 && r.Width < r.Height * 1.6 && r.Height < r.Width * 1.6;
            if (tiny || blot || (members.Count == 1 && area < medianArea * 0.3 && r.Height < charH * 0.7))
            {
                smalls.Add((r, area));
                continue;
            }

            bool graphic = r.Height > charH * 2.6 || (members.Count <= 2 && r.Height > charH * 1.8 && (double)area / r.Area > 0.5);
            EZoneKind kind = graphic ? EZoneKind.Graphic : EZoneKind.Text;
            int pad = Math.Max(2, (int)(charH * 0.15));
            bool blocky = graphic || (r.Height > charH * 1.4 && r.Width < r.Height * 4);
            if (blocky && engines.BarcodeReader != null)
            {
                // 方块状对象（比字高明显更高）可能是通用检测器漏掉的 DataMatrix：单独裁出再按 DM 读一次。
                ImageRect probe = r.Inflate(pad * 3, pad * 3).ClampTo(image.Width, image.Height);
                BarcodeReading? dm = engines.BarcodeReader.Read(image.Crop(probe), EZoneKind.DataMatrix, cancellationToken).FirstOrDefault();
                if (dm != null)
                {
                    Zone dz = MakeZone(EZoneKind.DataMatrix, r.Inflate(pad, pad));
                    dz.Options.Symbology = dm.Symbology;
                    result.Zones.Add(dz);
                    result.Readings[dz.Id] = dm.Offset(probe.X, probe.Y);
                    continue;
                }
            }

            // 读不出但具有二维码结构（定位图形 / L 形边）的方块：按二维码分区，译码失败会判 NG，而不是当普通图形放过。
            if (blocky && options.DetectFadedCodes && MatrixStructure.Classify(image, r) is EZoneKind matrixKind)
            {
                result.Zones.Add(MakeZone(matrixKind, r.Inflate(pad, pad)));
                continue;
            }

            result.Zones.Add(MakeZone(kind, r.Inflate(pad, pad)));
        }

        Mark("文字行/图形");

        // 小墨点：落在某文字行高度带内、且与该行水平相邻（≤ 1.5 字高）的是标点（句点、逗号、i 的点等）；
        // 冒号按结构认：两个大小相近、上下对齐的小点（版式上常与两侧文字隔开一段，作为对齐列）。其余才是杂墨。
        bool InTextBand(ImageRect r, double maxGap, bool allowGraphic = false)
        {
            double cy = r.Y + r.Height / 2.0;
            return result.Zones.Any(z => (z.Kind == EZoneKind.Text || (allowGraphic && z.Kind == EZoneKind.Graphic))
                && cy >= z.Rect.Y - charH * 0.2 && cy <= z.Rect.Bottom + charH * 0.2
                && HorizontalGap(z.Rect, r) <= maxGap);
        }

        bool ColonPartner((ImageRect Rect, int Area) a)
        {
            return smalls.Any(b => b.Rect != a.Rect
                && Math.Min(a.Rect.Right, b.Rect.Right) - Math.Max(a.Rect.X, b.Rect.X) >= Math.Min(a.Rect.Width, b.Rect.Width) * 0.5
                && Math.Abs(a.Rect.CenterY - b.Rect.CenterY) <= charH * 0.8
                && b.Area >= a.Area * 0.5 && b.Area <= a.Area * 2);
        }

        // 杂墨面积下限随印刷尺度：比约 (字高/6)² 还小的点（不到一个笔画见方）在良品上本来就会出现，换相机分辨率也保持同一物理尺度。
        int strayLimit = Math.Max(options.StrayInkArea, (int)Math.Round(charH * charH / 36));
        foreach ((ImageRect r, int area) in smalls)
        {
            bool punctuation = InTextBand(r, charH * 1.5) || (ColonPartner((r, area)) && InTextBand(r, charH * 6, allowGraphic: true));
                if (!punctuation && options.StrayInkArea > 0 && area >= strayLimit)
            {
                result.Findings.Add(new Finding("stray_ink", EVerdict.Fail, $"非预期墨迹/污点 {area}px", r));
            }
        }

        // 4. 人读文字关联：条码正下方/正上方、水平居中重叠的文字行。
        foreach (Zone code in result.Zones.Where(z => z.Kind == EZoneKind.Barcode1D).ToList())
        {
            Zone? best = null;
            double bestGap = double.MaxValue;
            foreach (Zone t in result.Zones.Where(z => z.Kind == EZoneKind.Text))
            {
                int overlap = Math.Min(t.Rect.Right, code.Rect.Right) - Math.Max(t.Rect.X, code.Rect.X);
                if (overlap < 0.6 * t.Rect.Width)
                {
                    continue;
                }

                double vgap = t.Rect.Y >= code.Rect.Bottom ? t.Rect.Y - code.Rect.Bottom : code.Rect.Y - t.Rect.Bottom;
                if (vgap < -2 || vgap > code.Rect.Height * 0.6)
                {
                    continue;
                }

                if (vgap < bestGap)
                {
                    bestGap = vgap;
                    best = t;
                }
            }

            if (best != null && options.LinkHumanReadableText)
            {
                result.HumanReadableLinks.Add((best.Id, code.Id));
            }
        }

        result.Zones.Sort((a, b) => a.Rect.Y != b.Rect.Y ? a.Rect.Y.CompareTo(b.Rect.Y) : a.Rect.X.CompareTo(b.Rect.X));
        Mark("杂墨/人读文字关联");
        return result;
    }

    /// <summary>两个框是否像同一个码被沿条方向切开的两段：条方向上首尾相接（间隙小），另一方向基本重合。</summary>
    private static bool AreSplitHalves(ImageRect a, ImageRect b)
    {
        static bool Stacked(int a0, int a1, int b0, int b1, int c0, int c1, int d0, int d1)
        {
            int overlap = Math.Min(a1, b1) - Math.Max(a0, b0);
            int gap = Math.Max(c0, d0) - Math.Min(c1, d1);
            return overlap >= 0.8 * Math.Min(a1 - a0, b1 - b0) && gap <= Math.Max(6, 0.3 * Math.Min(c1 - c0, d1 - d0));
        }

        return Stacked(a.X, a.Right, b.X, b.Right, a.Y, a.Bottom, b.Y, b.Bottom)
            || Stacked(a.Y, a.Bottom, b.Y, b.Bottom, a.X, a.Right, b.X, b.Right);
    }

    private static int HorizontalGap(ImageRect a, ImageRect b)
    {
        if (b.X >= a.Right)
        {
            return b.X - a.Right;
        }

        return a.X >= b.Right ? a.X - b.Right : 0;
    }

    /// <summary>
    /// 用墨迹连通域把读码器给出的粗略框扩展到完整符号。一维码定位点只是一条扫描线上起止符的中心，
    /// 因此先横向外扩 15%，再迭代并入与当前框相交的墨迹块（条码的条都很高，人读文字不与扫描线相交）。
    /// </summary>
    internal static ImageRect RefineToInk(BinaryMask ink, ImageRect seed, bool linear = true)
    {
        ImageRect search = seed.Inflate(seed.Width / 2 + 8, Math.Max(seed.Height, seed.Width) + 8).ClampTo(ink.Width, ink.Height);
        if (search.IsEmpty)
        {
            return seed;
        }

        List<Blob> blobs = ConnectedComponents.Find(ink.Crop(search), 2)
            .Select(b => new Blob { Label = b.Label, Area = b.Area, Bounds = b.Bounds.Offset(search.X, search.Y) })
            .ToList();
        // 先取与扫描线相交的墨迹块（条），以它们的中位宽度估计条宽；
        // 向两侧只并入间隙不超过 6 个窄条宽的块——一维码的静区 ≥ 10X，所以不会越过静区吞掉相邻的另一个码。
        ImageRect line = seed.Inflate(2, 1);
        var used = new bool[blobs.Count];
        var widths = new List<double>();
        ImageRect r = seed;
        for (int i = 0; i < blobs.Count; i++)
        {
            if (blobs[i].Bounds.Intersect(line).Area > 0)
            {
                used[i] = true;
                widths.Add(blobs[i].Bounds.Width);
                r = r.Union(blobs[i].Bounds);
            }
        }

        widths.Sort();
        // 窄条宽 ≈ 条宽的 25% 分位；码内最宽的空约 4X，静区 ≥ 10X，取 6 个窄条宽作为“仍属同一个码”的最大间隙。
        int maxGap = widths.Count > 0 ? Math.Max(3, (int)Math.Round(6 * widths[widths.Count / 4])) : Math.Max(2, seed.Width * 15 / 100);
        if (!linear)
        {
            // 二维码：读码器给出的框已是整个符号，只并入与它相交的模块块，不向外按间隙扩张（否则会吞进旁边的文字/条码）。
            return r;
        }

        bool grown = true;
        while (grown)
        {
            grown = false;
            for (int i = 0; i < blobs.Count; i++)
            {
                if (used[i])
                {
                    continue;
                }

                ImageRect bb = blobs[i].Bounds;
                bool sameRows = bb.Y < seed.Bottom + 1 && bb.Bottom > seed.Y - 1;
                int gap = bb.X >= r.Right ? bb.X - r.Right : r.X >= bb.Right ? r.X - bb.Right : 0;
                if (sameRows && gap <= maxGap)
                {
                    used[i] = true;
                    r = r.Union(bb);
                    grown = true;
                }
            }
        }

        return r;
    }
}
