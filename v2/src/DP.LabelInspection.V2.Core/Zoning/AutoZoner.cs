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
        int window = Math.Clamp(Math.Min(image.Width, image.Height) / 12, 15, 151);
        BinaryMask ink = Thresholding.Sauvola(image, window);
        LabelRegion? paper = options.DetectLabelRegion ? labelRegion ?? LabelRegionFinder.Find(image) : null;
        result.LabelRegion = paper?.Bounds;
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

        // 1. 可译码的码（整图多码读取）。
        if (engines.BarcodeReader != null)
        {
            IReadOnlyList<BarcodeReading> readings = engines.BarcodeReader.Read(image, EZoneKind.Auto, cancellationToken);
            foreach (BarcodeReading reading in readings)
            {
                if (exclusions.Any(e => reading.Bounds.CoveredBy(e) > 0.5) || (paper != null && paper.Coverage(reading.Bounds) < 0.5))
                {
                    continue;
                }

                EZoneKind kind = reading.Symbology.ToZoneKind();
                if (kind == EZoneKind.Auto)
                {
                    kind = EZoneKind.DataMatrix;
                }

                ImageRect bounds = RefineToInk(ink, reading.Bounds);
                if (kind == EZoneKind.Barcode1D && !BarStructure.LooksLinear(image, bounds))
                {
                    // 读码器在文字行上偶然命中（常见于 UPC-E/ITF），没有条/空结构，丢弃。
                    continue;
                }

                if (result.Zones.Any(z => z.Rect.IoU(bounds) > 0.5))
                {
                    continue;
                }

                Zone zone = MakeZone(kind, bounds);
                zone.Options.Symbology = reading.Symbology;
                result.Zones.Add(zone);
                result.Readings[zone.Id] = reading;
                ink.Clear(bounds.Inflate(1, 1));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. 不可译码的一维码候选。
        List<Blob> blobs = ConnectedComponents.Find(ink, Math.Max(1, options.NoiseArea));
        foreach (ImageRect bars in BarClusterFinder.Find(blobs))
        {
            if (result.Zones.Any(z => z.Rect.Intersect(bars).Area > 0))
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

                Zone zone = MakeZone(EZoneKind.Barcode1D, stripes.Inflate(2, 2));
                result.Zones.Add(zone);
                ink.Clear(zone.Rect);
            }
        }

        blobs = ConnectedComponents.Find(ink, Math.Max(1, options.NoiseArea));
        cancellationToken.ThrowIfCancellationRequested();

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
            if (tiny || (members.Count == 1 && area < medianArea * 0.3 && r.Height < charH * 0.7))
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

        // 小墨点：落在某文字行高度带内、且与该行水平相邻的是标点（冒号、句点、i 的点等），其余才是杂墨。
        foreach ((ImageRect r, int area) in smalls)
        {
            double cy = r.Y + r.Height / 2.0;
            bool punctuation = result.Zones.Any(z => z.Kind == EZoneKind.Text
                && cy >= z.Rect.Y - charH * 0.2 && cy <= z.Rect.Bottom + charH * 0.2
                && HorizontalGap(z.Rect, r) <= charH * 4);
            if (!punctuation && options.StrayInkArea > 0 && area >= options.StrayInkArea)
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
        return result;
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
    internal static ImageRect RefineToInk(BinaryMask ink, ImageRect seed)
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
