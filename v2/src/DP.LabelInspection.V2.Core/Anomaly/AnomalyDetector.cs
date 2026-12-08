using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>
/// 统计异常检测：配准 → 全局亮度补偿（中位差）→ 逐像素与 3×3 邻域均值比较取最小差（容忍亚像素抖动）→
/// 超限像素连通成块 → 面积评级。
/// </summary>
public sealed class AnomalyDetector
{
    private readonly GradingProfile _p;

    public AnomalyDetector(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <param name="region">检测图的标签纸面；给出时纸面外的像素不参与比较（标签裁切/贴标位置差异）。</param>
    public QualityMetric Detect(GrayImage image, ImageRect rect, AnomalyModel model, List<Finding> findings, Zoning.LabelRegion? region = null, IReadOnlyList<ImageRect>? exclude = null)
    {
        if (!model.IsValid)
        {
            findings.Add(new Finding("anomaly_model_invalid", EVerdict.Error, $"异常检测模型无效（良品数 {model.SampleCount}，至少 {AnomalyTrainer.MinSamples}）", rect));
            return new QualityMetric("anomaly_area", "异常面积", 0, 0, "px") { Note = "模型无效" };
        }

        var meanImg = new GrayImage(model.Width, model.Height, model.DecodeMean());
        byte[] std = model.DecodeStdDev();
        int w = model.Width;
        int h = model.Height;

        // 1. 全局配准：大模型只用中心 80% 配准，避免边缘（纸边、裁切差异）干扰。
        int inX = w >= 200 ? w / 10 : 0;
        int inY = h >= 200 ? h / 10 : 0;
        GrayImage core = inX > 0 || inY > 0 ? meanImg.Crop(new ImageRect(inX, inY, w - 2 * inX, h - 2 * inY)) : meanImg;
        MatchResult m = TemplateMatcher.Search(image, core, rect.X + inX, rect.Y + inY, Math.Max(0, model.SearchRadius));
        if (m.Score <= -1)
        {
            findings.Add(new Finding("anomaly_align_failed", EVerdict.Fail, "异常检测配准失败（区域越界或模型无纹理）", rect));
            return new QualityMetric("anomaly_area", "异常面积", 0, 0, "px") { Note = "配准失败" };
        }

        int gx = m.X - inX;
        int gy = m.Y - inY;

        // 2. 分块局部配准：容忍打印/拍摄造成的轻微旋转、拉伸（大模型才分块）。
        List<(ImageRect Model, int Dx, int Dy)> tiles = TileAligner.Align(image, meanImg, gx, gy, out int tileColumns);
        int tile = TileAligner.TileSize(w, h);

        // 3. 亮度补偿：全部可比像素的中位差。
        var sampleDiffs = new List<double>();
        foreach ((ImageRect tr, int dx, int dy) in tiles)
        {
            for (int y = tr.Y; y < tr.Bottom; y += 3)
            {
                for (int x = tr.X; x < tr.Right; x += 3)
                {
                    int ix = x + dx;
                    int iy = y + dy;
                    if (ix >= 0 && iy >= 0 && ix < image.Width && iy < image.Height && (region == null || region.Contains(ix, iy)))
                    {
                        sampleDiffs.Add(image[ix, iy] - meanImg[x, y]);
                    }
                }
            }
        }

        double offset = sampleDiffs.Count > 0 ? ImageOps.Median(sampleDiffs.ToArray()) : 0;

        // 4. 逐像素：实际值落在均值图 (2t+1)² 邻域的 [最小, 最大] 区间外、且超出 max(kσ, 最小灰度差) 记为异常。
        //    邻域区间容忍 t 像素以内的错位/边缘抖动；用可分离的最小/最大滤波，耗时与 t 无关。
        int tol = Math.Max(1, model.EdgeTolerance);
        byte[] lo = LocalExtreme(meanImg.Pixels, w, h, tol, max: false);
        byte[] hi = LocalExtreme(meanImg.Pixels, w, h, tol, max: true);
        byte[] sdMax = LocalExtreme(std, w, h, tol, max: true);

        // 证据核：在更宽（+2px）的错位容忍下仍然异常的像素。整行笔画边缘的 1–3px 偏移（打印/拍摄正常波动）
        // 在宽容忍下会消失，真正的缺墨/多墨不会；只保留含有证据核的异常块。
        int tolCore = Math.Max(tol, model.CoreTolerance ?? tol + 2);
        byte[] lo2 = LocalExtreme(meanImg.Pixels, w, h, tolCore, max: false);
        byte[] hi2 = LocalExtreme(meanImg.Pixels, w, h, tolCore, max: true);
        byte[] sd2 = LocalExtreme(std, w, h, tolCore, max: true);
        // 掩码建在模型坐标系里：各块位移不同也不会在块缝处漏掉/重复像素，异常块不会被块缝切断。
        var mask = new BinaryMask(w, h);
        var coreMask = new BinaryMask(w, h);
        int compared = 0;
        foreach ((ImageRect tr, int dx, int dy) in tiles)
        {
            for (int y = tr.Y; y < tr.Bottom; y++)
            {
                int iy = y + dy;
                if (iy < 0 || iy >= image.Height)
                {
                    continue;
                }

                for (int x = tr.X; x < tr.Right; x++)
                {
                    int ix = x + dx;
                    if (ix < 0 || ix >= image.Width || (region != null && !region.Contains(ix, iy)) || Excluded(exclude, ix, iy))
                    {
                        continue;
                    }

                    compared++;
                    int i = y * w + x;
                    double v = image.Pixels[iy * image.Width + ix] - offset;
                    double limit = Math.Max(model.Sigma * sdMax[i], model.MinDifference);
                    if (v < lo[i] - limit || v > hi[i] + limit)
                    {
                        mask[x, y] = true;
                        double limit2 = Math.Max(model.Sigma * sd2[i], model.MinDifference);
                        if (v < lo2[i] - limit2 || v > hi2[i] + limit2)
                        {
                            coreMask[x, y] = true;
                        }
                    }
                }
            }
        }

        List<Blob> blobs = ConnectedComponents.Find(mask, 2, out int[] blobLabels);
        var coreCount = new Dictionary<int, int>();
        for (int i = 0; i < coreMask.Data.Length; i++)
        {
            if (coreMask.Data[i] && blobLabels[i] > 0)
            {
                coreCount[blobLabels[i]] = coreCount.GetValueOrDefault(blobLabels[i]) + 1;
            }
        }

        blobs = blobs.Where(b => coreCount.GetValueOrDefault(b.Label) >= 3).ToList();
        int maxArea = blobs.Count == 0 ? 0 : blobs.Max(b => b.Area);
        foreach (Blob b in blobs.Where(b => b.Area > model.MaxDefectArea).OrderByDescending(b => b.Area).Take(10))
        {
            (int bx, int by) = TileShift(b.Bounds);
            findings.Add(new Finding("anomaly", EVerdict.Fail, $"与良品统计不一致 {b.Area}px", b.Bounds.Offset(bx, by)));
        }

        (int, int) TileShift(ImageRect r)
        {
            int cx = Math.Clamp((r.X + r.Width / 2) / tile, 0, tileColumns - 1);
            int cy = Math.Clamp((r.Y + r.Height / 2) / tile, 0, (h + tile - 1) / tile - 1);
            (_, int dx, int dy) = tiles[cy * tileColumns + cx];
            return (dx, dy);
        }

        long excludedArea = exclude?.Sum(r => (long)r.Intersect(new ImageRect(gx, gy, w, h)).Area) ?? 0;
        double coverage = (double)compared / Math.Max(1, w * h - excludedArea);
        double grade = _p.DefectAreaRatio.Continuous((double)maxArea / Math.Max(1, model.MaxDefectArea));
        if (coverage < 0.5)
        {
            findings.Add(new Finding("anomaly_low_coverage", EVerdict.Review, $"只有 {coverage:P0} 的区域可与良品比对（标签偏出视野或纸面定位异常）", rect));
        }

        return new QualityMetric("anomaly_area", "最大异常块", maxArea, grade, "px")
        {
            Note = $"良品 {model.SampleCount} 张，相关度 {m.Score:F2}，亮度补偿 {offset:+0;-0;0}，比对覆盖 {coverage:P0}" + (tiles.Count > 1 ? $"，分 {tiles.Count} 块局部配准" : ""),
        };
    }

    private static bool Excluded(IReadOnlyList<ImageRect>? exclude, int x, int y)
    {
        if (exclude == null)
        {
            return false;
        }

        foreach (ImageRect r in exclude)
        {
            if (r.Contains(x, y))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>方形邻域 (2r+1)² 的最小/最大值（可分离实现）。</summary>
    internal static byte[] LocalExtreme(byte[] src, int w, int h, int r, bool max)
    {
        var tmp = new byte[src.Length];
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                byte best = src[row + x];
                for (int k = Math.Max(0, x - r); k <= Math.Min(w - 1, x + r); k++)
                {
                    byte v = src[row + k];
                    best = max ? Math.Max(best, v) : Math.Min(best, v);
                }

                tmp[row + x] = best;
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte best = tmp[y * w + x];
                for (int k = Math.Max(0, y - r); k <= Math.Min(h - 1, y + r); k++)
                {
                    byte v = tmp[k * w + x];
                    best = max ? Math.Max(best, v) : Math.Min(best, v);
                }

                dst[y * w + x] = best;
            }
        }

        return dst;
    }
}
