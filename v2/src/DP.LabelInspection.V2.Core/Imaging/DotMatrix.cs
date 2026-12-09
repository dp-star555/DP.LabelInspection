using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>
/// 喷码点阵字：一个字由许多分离的墨点组成，按连通域切字会把每个点当成一块（满屏“断笔/多印”）。
/// 判定为点阵行时，逐步加大方形膨胀核，统计连通块数：先随点连成字快速下降，然后在“每个字一块”处
/// 停留一段（平台），再往大就字与字相连。取最早的足够长的平台起点作为连点尺寸——不需要事先知道点距和字数。
/// 普通字（主体墨块接近整行高）不处理，原样返回。
/// </summary>
public static class DotMatrix
{
    /// <summary>点阵行返回连点后的掩码（<paramref name="kernel"/> &gt; 1），否则返回原掩码（kernel = 1）。</summary>
    public static BinaryMask Join(BinaryMask ink, out int kernel)
    {
        kernel = 1;
        List<Blob> blobs = ConnectedComponents.Find(ink, 1);
        if (blobs.Count < 10)
        {
            return ink;
        }

        // 行内墨迹高度与按墨量加权的墨块高度：点阵字的墨几乎全在小点里，普通字的墨在整字高的块里。
        int[] tops = blobs.Select(b => b.Bounds.Y).OrderBy(v => v).ToArray();
        int[] bottoms = blobs.Select(b => b.Bounds.Bottom).OrderBy(v => v).ToArray();
        double lineH = bottoms[(int)(0.95 * (bottoms.Length - 1))] - tops[(int)(0.05 * (tops.Length - 1))];
        if (lineH < 8)
        {
            return ink;
        }

        double weightedH = WeightedMedian(blobs.Select(b => ((double)b.Bounds.Height, (double)b.Area)).ToList());
        if (weightedH > 0.4 * lineH)
        {
            return ink;
        }

        int maxK = Math.Max(3, (int)(lineH / 3));
        var counts = new List<(int k, int n)>();
        for (int k = 2; k <= maxK; k++)
        {
            counts.Add((k, ConnectedComponents.Find(Morphology.Dilate(ink, k, k), 1).Count));
        }

        // 平台：块数在连续几个核尺寸上不变。字级平台在前（核小），字连成词后还会出现更长的平台，
        // 所以取“足够长”（≥ 最长平台的 60%、至少 2 档）的最早一个平台。
        var plateaus = new List<(int start, int len)>();
        for (int i = 0; i < counts.Count;)
        {
            int j = i;
            while (j + 1 < counts.Count && counts[j + 1].n == counts[i].n)
            {
                j++;
            }

            if (counts[i].n <= 0.6 * blobs.Count)
            {
                plateaus.Add((i, j - i + 1));
            }

            i = j + 1;
        }

        int bestLen = plateaus.Count > 0 ? plateaus.Max(p => p.len) : 0;
        int bestStart = -1;
        foreach ((int start, int len) in plateaus)
        {
            if (len >= Math.Max(2, 0.6 * bestLen))
            {
                bestStart = start;
                break;
            }
        }

        if (bestStart < 0)
        {
            return ink;
        }

        kernel = counts[bestStart].k;
        return Morphology.Dilate(ink, kernel, kernel);
    }

    private static double WeightedMedian(List<(double v, double w)> items)
    {
        items.Sort((a, b) => a.v.CompareTo(b.v));
        double total = items.Sum(x => x.w);
        double acc = 0;
        foreach ((double v, double w) in items)
        {
            acc += w;
            if (acc >= total / 2)
            {
                return v;
            }
        }

        return items[^1].v;
    }
}
