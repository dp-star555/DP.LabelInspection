using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 局部反光/过曝检测（成像问题，不是印刷问题）：纸面上明显亮于纸面基准、接近饱和的成片区域。
/// 反光处的条/字被“洗掉”，读不出或评级低不能判为印刷不良。纸面本身已经饱和（曝光偏高的现场）时无法区分，返回空。
/// 只看相对纸面基准的亮度，与曝光、相机无关。
/// </summary>
public static class GlareDetector
{
    public static List<ImageRect> Find(GrayImage image, LabelRegion? paper)
    {
        var found = new List<ImageRect>();
        ImageRect area = paper?.Bounds ?? image.Bounds;
        if (area.Width < 16 || area.Height < 16)
        {
            return found;
        }

        int[] hist = Thresholding.Histogram(image, area);
        int paperLevel = Thresholding.Percentile(hist, 0.75);
        if (paperLevel >= 240)
        {
            return found;
        }

        // 在缩小图上找（块均值天然抑制噪声）：亮度超过 纸面 + 60%·(255 − 纸面) 且不低于 245 的连片区域。
        int factor = Math.Max(1, Math.Min(image.Width, image.Height) / 500);
        GrayImage small = ImageOps.Shrink(image, factor);
        int threshold = Math.Max(245, (int)Math.Round(paperLevel + 0.6 * (255 - paperLevel)));
        var bright = new BinaryMask(small.Width, small.Height);
        int sx0 = area.X / factor;
        int sy0 = area.Y / factor;
        int sx1 = Math.Min(small.Width, area.Right / factor);
        int sy1 = Math.Min(small.Height, area.Bottom / factor);
        for (int y = sy0; y < sy1; y++)
        {
            for (int x = sx0; x < sx1; x++)
            {
                if (small[x, y] >= threshold && (paper == null || paper.Contains(x * factor + factor / 2, y * factor + factor / 2)))
                {
                    bright[x, y] = true;
                }
            }
        }

        bright = Morphology.Open(bright, 3, 3);
        long paperArea = (long)(sx1 - sx0) * (sy1 - sy0);
        int minArea = (int)Math.Max(40, paperArea / 1000);
        foreach (Blob b in ConnectedComponents.Find(bright, minArea))
        {
            ImageRect r = b.Bounds;
            found.Add(new ImageRect(r.X * factor, r.Y * factor, r.Width * factor, r.Height * factor).ClampTo(image.Width, image.Height));
        }

        return found;
    }
}
