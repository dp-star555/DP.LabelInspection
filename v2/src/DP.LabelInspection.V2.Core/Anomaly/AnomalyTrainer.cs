using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>由多张良品训练逐像素统计模型。</summary>
public static class AnomalyTrainer
{
    public const int MinSamples = 3;

    /// <param name="samples">每张良品图及其中该区域的位置（已经过整体定位）。</param>
    public static AnomalyModel Train(IReadOnlyList<(GrayImage Image, ImageRect Rect)> samples, int searchRadius = 6)
    {
        if (samples.Count < MinSamples)
        {
            throw new ArgumentException($"至少需要 {MinSamples} 张良品才能训练（当前 {samples.Count} 张）");
        }

        ImageRect r0 = samples[0].Rect.ClampTo(samples[0].Image.Width, samples[0].Image.Height);
        if (r0.Width < 4 || r0.Height < 4)
        {
            throw new ArgumentException("区域超出图像或过小");
        }

        GrayImage template = samples[0].Image.Crop(r0);
        if (ImageOps.StdDev(template.Pixels.Select(b => (double)b).ToArray()) < 8)
        {
            throw new ArgumentException("区域内几乎没有图案（空白纸面），无法用于配准训练；请框选包含固定内容的区域");
        }

        int n = template.Pixels.Length;
        var sum = new double[n];
        var sq = new double[n];
        int used = 0;
        foreach ((GrayImage img, ImageRect rect) in samples)
        {
            MatchResult m = TemplateMatcher.Search(img, template, rect.X, rect.Y, Math.Max(0, searchRadius));
            if (m.Score < 0.5)
            {
                throw new ArgumentException($"有良品无法与首张配准（相关度 {m.Score:F2}），请检查样本是否同一版式");
            }

            GrayImage crop = AlignTiles(img, template, m.X, m.Y);

            // 样本间曝光差：按与首张的中位差补偿（纸面占多数，中位差≈纸面亮度差）。
            var diffs = new double[n];
            for (int i = 0; i < n; i++)
            {
                diffs[i] = crop.Pixels[i] - template.Pixels[i];
            }

            double offset = ImageOps.Median(diffs);
            for (int i = 0; i < n; i++)
            {
                double v = Math.Clamp(crop.Pixels[i] - offset, 0, 255);
                sum[i] += v;
                sq[i] += v * v;
            }

            used++;
        }

        var mean = new byte[n];
        var std = new byte[n];
        for (int i = 0; i < n; i++)
        {
            double mu = sum[i] / used;
            double var = Math.Max(0, sq[i] / used - mu * mu) * used / (used - 1);
            mean[i] = (byte)Math.Clamp(Math.Round(mu), 0, 255);
            std[i] = (byte)Math.Clamp(Math.Round(Math.Sqrt(var)), 0, 255);
        }

        return new AnomalyModel
        {
            Width = template.Width,
            Height = template.Height,
            Mean = Convert.ToBase64String(mean),
            StdDev = Convert.ToBase64String(std),
            SampleCount = used,
            TrainedAt = DateTime.Now,
            SearchRadius = searchRadius,
        };
    }

    /// <summary>
    /// 整标良品模型：在首张良品上自动定位标签纸面作为区域，其余良品按大范围 NCC 配准。
    /// 每张不同的可变内容（序列号、批次码）在样本间方差大，自动变得宽容；固定内容（标题、Logo、固定文字、版式）则严格比对。
    /// </summary>
    public static (AnomalyModel Model, ImageRect Rect) TrainLabel(IReadOnlyList<GrayImage> goods)
    {
        if (goods.Count < MinSamples)
        {
            throw new ArgumentException($"至少需要 {MinSamples} 张良品才能训练（当前 {goods.Count} 张）");
        }

        GrayImage first = goods[0];
        ImageRect rect = Zoning.LabelRegionFinder.Find(first)?.Bounds
            ?? first.Bounds.Inflate(-first.Width / 50, -first.Height / 50);
        int radius = Math.Max(16, Math.Min(rect.Width, rect.Height) / 8);
        AnomalyModel model = Train(goods.Select(g => (g, rect)).ToList(), radius);
        // 允许的缺陷面积跟随印刷尺度：约 (笔画宽/2)²，即半个笔画见方——比它小的差异在不同良品之间本来就会出现。
        var mean = new GrayImage(model.Width, model.Height, model.DecodeMean());
        double stroke = TypicalStrokeWidth(mean);
        model.MaxDefectArea = Math.Max(12, (int)Math.Round(stroke * stroke / 2));

        // 边缘容差跟随笔画宽：容差 ≥ 半笔画时，整段笔画缺失也落在局部极值区间内而漏检，所以细字只给 1 px。
        model.EdgeTolerance = Math.Clamp((int)Math.Round(stroke / 5), 1, 2);
        // 核心容差不超过半笔画减一：大于它时，整段笔画缺失的像素在核心邻域里总能“借到”纸面亮度而不算越界。
        model.CoreTolerance = Math.Clamp((int)(stroke / 2) - 1, model.EdgeTolerance, model.EdgeTolerance + 2);
        model.StrokeWidth = Math.Round(stroke, 1);
        return (model, rect);
    }

    /// <summary>
    /// 典型笔画宽：墨迹距离变换“脊线”（局部极大）值的中位数 × 2。
    /// 用脊线而不是全部墨迹像素，粗大的色块（条码宽条、二维码模块团）不会把细字的笔画宽拉大。
    /// </summary>
    internal static double TypicalStrokeWidth(GrayImage image)
    {
        BinaryMask ink = Thresholding.Global(image, Thresholding.Otsu(Thresholding.Histogram(image)));
        float[] dt = DistanceTransform.Compute(ink);
        int w = image.Width;
        int h = image.Height;
        var ridge = new List<float>();
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                float v = dt[i];
                if (!ink.Data[i] || v <= 0)
                {
                    continue;
                }

                if (v >= dt[i - 1] && v >= dt[i + 1] && v >= dt[i - w] && v >= dt[i + w])
                {
                    ridge.Add(v);
                }
            }
        }

        if (ridge.Count == 0)
        {
            return 8;
        }

        ridge.Sort();
        return Math.Max(1, 2 * ridge[ridge.Count / 2] - 0.5);
    }

    /// <summary>
    /// 大区域按块做局部配准后拼回与模板同尺寸的图（容忍轻微旋转/拉伸，避免均值图被错位模糊）。
    /// 分块规则与 <see cref="AnomalyDetector"/> 一致。
    /// </summary>
    internal static GrayImage AlignTiles(GrayImage img, GrayImage template, int gx, int gy)
    {
        int w = template.Width;
        int h = template.Height;
        var dst = new byte[w * h];
        foreach ((ImageRect tr, int dx, int dy) in TileAligner.Align(img, template, gx, gy, out _))
        {
            for (int y = tr.Y; y < tr.Bottom; y++)
            {
                for (int x = tr.X; x < tr.Right; x++)
                {
                    dst[y * w + x] = img.GetClamped(x + dx, y + dy);
                }
            }
        }

        return new GrayImage(w, h, dst);
    }
}
