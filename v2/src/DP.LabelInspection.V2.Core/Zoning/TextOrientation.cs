using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 判断标签上的文字行是横排还是竖排（整张标签转了 90°，相机/贴标方向因现场而异）。
/// 只看“字符大小”的墨迹块（去掉条码的条、框线、大图形），分别沿水平/竖直方向按字间距膨胀，
/// 统计连成细长行的面积：哪个方向成行多，文字就是哪个方向。与标签版式、字体无关。
/// </summary>
public static class TextOrientation
{
    /// <summary>文字行是竖直方向时返回 true（需旋转 90° 后再分区/识别）。证据不足时返回 false。</summary>
    public static bool IsVertical(GrayImage image, LabelRegion? paper = null)
    {
        // 方向只需要“字符块排成行”的粗尺度信息：大图先缩小算（耗时约 1/3）。
        // 缩小后字符可能粘连、证据变弱：横竖哪边都不占明显优势时，再用原图复核一次，不拿速度换误判。
        int factor = Math.Max(1, Math.Min(image.Width, image.Height) / 700);
        (double horizontal, double vertical) = LineEvidence(image, paper, factor);
        if (factor > 1 && vertical <= 1.5 * horizontal && horizontal <= 1.5 * vertical)
        {
            (horizontal, vertical) = LineEvidence(image, paper, 1);
        }

        return vertical > 1.5 * horizontal && vertical > 0;
    }

    /// <summary>按 factor 缩小后统计横向/竖向成行面积（证据不足返回 0,0）。</summary>
    private static (double Horizontal, double Vertical) LineEvidence(GrayImage image, LabelRegion? paper, int factor)
    {
        GrayImage small = factor > 1 ? ImageOps.Shrink(image, factor) : image;
        int window = Math.Clamp(Math.Min(small.Width, small.Height) / 12, 15, 151);
        BinaryMask ink = Thresholding.Sauvola(small, window);
        if (paper != null)
        {
            for (int y = 0; y < ink.Height; y++)
            {
                for (int x = 0; x < ink.Width; x++)
                {
                    if (ink[x, y] && !paper.Contains(x * factor + factor / 2, y * factor + factor / 2))
                    {
                        ink[x, y] = false;
                    }
                }
            }
        }
        List<Blob> blobs = ConnectedComponents.Find(ink, 4, out int[] labels);
        if (blobs.Count < 6)
        {
            return (0, 0);
        }

        // 字符尺寸有两种稳健估计：按个数的中位数（大图形、二维码不会拉大它）与按面积加权的中位数（大量碎点、杂点不会拉小它）。
        // 两个尺度都算一遍横/竖成行面积再求和，任何一种干扰只影响其中一个尺度。
        List<Blob> shaped = blobs.Where(b => b.Bounds.Width <= 4 * b.Bounds.Height && b.Bounds.Height <= 4 * b.Bounds.Width && Math.Max(b.Bounds.Width, b.Bounds.Height) >= 5).ToList();
        if (shaped.Count < 6)
        {
            return (0, 0);
        }

        var scales = new SortedSet<double>
        {
            ImageOps.Median(shaped.Select(b => (double)Math.Max(b.Bounds.Width, b.Bounds.Height)).ToArray()),
            AreaWeightedMedianSize(shaped),
        };
        double horizontal = 0;
        double vertical = 0;
        foreach (double charSize in scales)
        {
            var chars = new BinaryMask(ink.Width, ink.Height);
            var keep = new HashSet<int>(shaped.Where(b => Math.Max(b.Bounds.Width, b.Bounds.Height) >= charSize * 0.4 && Math.Max(b.Bounds.Width, b.Bounds.Height) <= charSize * 2.5).Select(b => b.Label));
            if (keep.Count < 6)
            {
                continue;
            }

            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] > 0 && keep.Contains(labels[i]))
                {
                    chars.Data[i] = true;
                }
            }

            int gap = Math.Max(2, (int)Math.Round(charSize * 0.6));
            horizontal += LineArea(Morphology.Dilate(chars, gap, 1), vertical: false);
            vertical += LineArea(Morphology.Dilate(chars, 1, gap), vertical: true);
        }

        return (horizontal, vertical);
    }

    private static double AreaWeightedMedianSize(List<Blob> blobs)
    {
        if (blobs.Count == 0)
        {
            return 0;
        }

        var sorted = blobs.Select(b => (Size: (double)Math.Max(b.Bounds.Width, b.Bounds.Height), b.Area)).OrderBy(t => t.Size).ToList();
        long total = sorted.Sum(t => (long)t.Area);
        long acc = 0;
        foreach ((double size, int area) in sorted)
        {
            acc += area;
            if (acc * 2 >= total)
            {
                return size;
            }
        }

        return sorted[^1].Size;
    }

    /// <summary>膨胀后细长（长边 ≥ 3 倍短边）连通域的外接框面积之和。</summary>
    private static double LineArea(BinaryMask merged, bool vertical)
    {
        double sum = 0;
        foreach (Blob b in ConnectedComponents.Find(merged, 1))
        {
            int along = vertical ? b.Bounds.Height : b.Bounds.Width;
            int across = vertical ? b.Bounds.Width : b.Bounds.Height;
            if (along >= 3 * across)
            {
                sum += b.Bounds.Area;
            }
        }

        return sum;
    }
}
