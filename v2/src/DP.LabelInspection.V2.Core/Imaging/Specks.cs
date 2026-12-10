using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>
/// 文字区里的细小墨点（纸纤维、底材麻点、灰尘、噪声）。按“主体墨块”的高度判断什么算细小：
/// 把墨块按面积从大到小累加到总墨量的 90%，这些是主体（字），其高度中位数作为字高参考；
/// 长宽都小于字高 20% 的孤立墨块算细小墨点。墨点再多也不会被当成字高参考。
/// </summary>
public static class Specks
{
    /// <summary>主体墨块的高度中位数（没有墨块时为 0）。</summary>
    public static double ReferenceHeight(IReadOnlyList<Blob> blobs)
    {
        if (blobs.Count == 0)
        {
            return 0;
        }

        long total = blobs.Sum(b => (long)b.Area);
        var major = new List<double>();
        long acc = 0;
        foreach (Blob b in blobs.OrderByDescending(b => b.Area))
        {
            major.Add(b.Bounds.Height);
            acc += b.Area;
            if (acc >= 0.9 * total)
            {
                break;
            }
        }

        return ImageOps.Median(major.ToArray());
    }

    public static bool IsSpeck(Blob b, double referenceHeight)
    {
        double lim = Math.Max(2, 0.2 * referenceHeight);
        return b.Bounds.Width < lim && b.Bounds.Height < lim;
    }

    /// <summary>去掉细小墨点后的掩码（只用于切行、定范围这类统计，不改原掩码）。</summary>
    public static BinaryMask Remove(BinaryMask ink)
    {
        List<Blob> blobs = ConnectedComponents.Find(ink, 1, out int[] labels);
        double h = ReferenceHeight(blobs);
        var drop = new HashSet<int>(blobs.Where(b => IsSpeck(b, h)).Select(b => b.Label));
        if (drop.Count == 0)
        {
            return ink;
        }

        var clean = new BinaryMask(ink.Width, ink.Height);
        for (int i = 0; i < labels.Length; i++)
        {
            clean.Data[i] = labels[i] != 0 && !drop.Contains(labels[i]);
        }

        return clean;
    }
}
