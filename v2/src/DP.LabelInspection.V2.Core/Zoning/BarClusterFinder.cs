using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 基于“平行细长条簇”的一维码候选检测，不依赖译码：即使条码严重缺墨读不出，也能被找到并判 NG，
/// 而不是在自动分区中消失（这是自动模式下最危险的漏检）。
/// </summary>
public static class BarClusterFinder
{
    public static List<ImageRect> Find(List<Blob> blobs, int minBars = 8)
    {
        var result = new List<ImageRect>();
        result.AddRange(FindOriented(blobs, vertical: true, minBars));
        result.AddRange(FindOriented(blobs, vertical: false, minBars));
        return result;
    }

    private static IEnumerable<ImageRect> FindOriented(List<Blob> blobs, bool vertical, int minBars)
    {
        int Long(Blob b)
        {
            return vertical ? b.Bounds.Height : b.Bounds.Width;
        }

        int Short(Blob b)
        {
            return vertical ? b.Bounds.Width : b.Bounds.Height;
        }

        int Pos(Blob b)
        {
            return vertical ? b.Bounds.X : b.Bounds.Y;
        }

        List<Blob> bars = blobs.Where(b => Long(b) >= 15 && Long(b) >= 3 * Short(b) && b.FillRatio > 0.5).OrderBy(Pos).ToList();
        var used = new bool[bars.Count];
        for (int i = 0; i < bars.Count; i++)
        {
            if (used[i])
            {
                continue;
            }

            var cluster = new List<Blob> { bars[i] };
            used[i] = true;
            Blob last = bars[i];
            for (int j = i + 1; j < bars.Count; j++)
            {
                if (used[j])
                {
                    continue;
                }

                Blob b = bars[j];
                int gap = Pos(b) - (vertical ? last.Bounds.Right : last.Bounds.Bottom);
                double overlap = vertical
                    ? Math.Min(b.Bounds.Bottom, last.Bounds.Bottom) - Math.Max(b.Bounds.Y, last.Bounds.Y)
                    : Math.Min(b.Bounds.Right, last.Bounds.Right) - Math.Max(b.Bounds.X, last.Bounds.X);
                double minLong = Math.Min(Long(b), Long(last));
                if (gap > Math.Max(4, 4 * Short(last)) + 2)
                {
                    if (gap > Long(last))
                    {
                        break;
                    }

                    continue;
                }

                if (overlap >= 0.7 * minLong)
                {
                    cluster.Add(b);
                    used[j] = true;
                    last = b;
                }
            }

            if (cluster.Count >= minBars)
            {
                ImageRect r = cluster[0].Bounds;
                foreach (Blob b in cluster)
                {
                    r = r.Union(b.Bounds);
                }

                yield return r;
            }
        }
    }
}
