using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 找出图像中的标签纸面，自动分区只在纸面内进行。相机视野常带入底纸纹理、设备、黑边，这些区域参与分区会产生大量误检。
/// 方法：在降采样均值图上扫描一组亮度阈值，取每个阈值下最大的亮连通域并填充其内部（文字/码占据的“洞”），
/// 选“面积 × 矩形度²”最高者——标签是一块实心的近似矩形，而亮的设备部件/底纸纹理不是。
/// 不依赖曝光：标签灰度 140 还是 250 都能找到。纸面占满视野或找不到明显纸面时返回 null（不限制）。
/// </summary>
public static class LabelRegionFinder
{
    public static LabelRegion? Find(GrayImage image)
    {
        int s = Math.Max(2, Math.Min(image.Width, image.Height) / 200);
        int bw = image.Width / s;
        int bh = image.Height / s;
        if (bw < 20 || bh < 20)
        {
            return null;
        }

        var means = new byte[bw * bh];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int sum = 0;
                for (int y = by * s; y < by * s + s; y++)
                {
                    int row = y * image.Width;
                    for (int x = bx * s; x < bx * s + s; x++)
                    {
                        sum += image.Pixels[row + x];
                    }
                }

                means[by * bw + bx] = (byte)(sum / (s * s));
            }
        }

        int total = bw * bh;
        // 各阈值相互独立：并行计算（约 50 个阈值，每个一次连通域 + 填洞），再按阈值顺序汇总，结果与串行一致。
        var thresholds = Enumerable.Range(0, 51).Select(i => 40 + 4 * i).ToArray();
        var slots = new (int T, double Score, BinaryMask Mask, ImageRect Box)?[thresholds.Length];
        System.Threading.Tasks.Parallel.For(0, thresholds.Length, ti =>
        {
            int t = thresholds[ti];
            var bright = new BinaryMask(bw, bh);
            for (int i = 0; i < means.Length; i++)
            {
                bright.Data[i] = means[i] > t;
            }

            List<Blob> blobs = ConnectedComponents.Find(bright, Math.Max(4, total / 50), out int[] labels);
            Blob? largest = null;
            foreach (Blob b in blobs)
            {
                if (largest == null || b.Area > largest.Area)
                {
                    largest = b;
                }
            }

            if (largest == null || largest.Area < total * 0.08)
            {
                return;
            }

            ImageRect box = largest.Bounds;
            int edges = (box.X <= 0 ? 1 : 0) + (box.Y <= 0 ? 1 : 0) + (box.Right >= bw ? 1 : 0) + (box.Bottom >= bh ? 1 : 0);
            if (edges > 1)
            {
                // 贴两条以上图像边：是背景（或纸面已溢出视野），不是一张完整的标签。
                return;
            }

            BinaryMask filled = FillHoles(labels, largest.Label, bw, bh, out int area);
            double rect = (double)area / box.Area;
            double score = area * rect * rect;
            slots[ti] = (t, score, filled, box);
        });
        var candidates = slots.Where(c => c.HasValue).Select(c => c!.Value).ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        // 在得分接近最优（≥90%）的阈值中取最高的：纸面边缘外常有略暗的底纸/阴影，
        // 低阈值会把它们并进来而得分几乎不变，高阈值才贴合真正的纸边。
        double top = candidates.Max(c => c.Score);
        if (top < total * 0.08 * 0.85 * 0.85)
        {
            return null;
        }

        var chosen = candidates.Where(c => c.Score >= top * 0.9).OrderByDescending(c => c.T).First();
        BinaryMask best = chosen.Mask;
        ImageRect bestBox = chosen.Box;

        // 向内收缩，避开圆角、纸边阴影和底纸纹理的毛边。
        int marginBlocks = Math.Max(2, Math.Min(bestBox.Width, bestBox.Height) / 80 + 1);
        BinaryMask inner = Morphology.Erode(best, 2 * marginBlocks + 1, 2 * marginBlocks + 1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < bh; y++)
        {
            for (int x = 0; x < bw; x++)
            {
                if (inner[x, y])
                {
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        if (maxX < 0)
        {
            return null;
        }

        var bounds = new ImageRect(minX * s, minY * s, (maxX - minX + 1) * s, (maxY - minY + 1) * s).ClampTo(image.Width, image.Height);
        return new LabelRegion(bounds, inner, s);
    }

    /// <summary>连通域 + 其内部从图像边界泛洪不到的部分。</summary>
    private static BinaryMask FillHoles(int[] labels, int label, int bw, int bh, out int area)
    {
        var outside = new BinaryMask(bw, bh);
        var stack = new Stack<int>();
        void Push(int x, int y)
        {
            int i = y * bw + x;
            if (!outside.Data[i] && labels[i] != label)
            {
                outside.Data[i] = true;
                stack.Push(i);
            }
        }

        for (int x = 0; x < bw; x++)
        {
            Push(x, 0);
            Push(x, bh - 1);
        }

        for (int y = 0; y < bh; y++)
        {
            Push(0, y);
            Push(bw - 1, y);
        }

        while (stack.Count > 0)
        {
            int i = stack.Pop();
            int x = i % bw;
            int y = i / bw;
            if (x > 0)
            {
                Push(x - 1, y);
            }

            if (x < bw - 1)
            {
                Push(x + 1, y);
            }

            if (y > 0)
            {
                Push(x, y - 1);
            }

            if (y < bh - 1)
            {
                Push(x, y + 1);
            }
        }

        var filled = new BinaryMask(bw, bh);
        area = 0;
        for (int i = 0; i < filled.Data.Length; i++)
        {
            filled.Data[i] = !outside.Data[i];
            if (filled.Data[i])
            {
                area++;
            }
        }

        return filled;
    }
}
