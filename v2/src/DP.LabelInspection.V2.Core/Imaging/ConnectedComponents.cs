using System;
using System.Collections.Generic;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>8 连通域标记（两遍扫描 + 并查集）。</summary>
public static class ConnectedComponents
{
    public static List<Blob> Find(BinaryMask mask, int minArea = 1)
    {
        return Find(mask, minArea, out _);
    }

    public static List<Blob> Find(BinaryMask mask, int minArea, out int[] labels)
    {
        int w = mask.Width;
        int h = mask.Height;
        labels = new int[w * h];
        var parent = new List<int> { 0 };
        Span<int> nbr = stackalloc int[4];
        int next = 1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!mask.Data[i])
                {
                    continue;
                }

                int best = 0;
                // 已访问的 4 个邻居：左、左上、上、右上
                nbr[0] = x > 0 ? labels[i - 1] : 0;
                nbr[1] = x > 0 && y > 0 ? labels[i - w - 1] : 0;
                nbr[2] = y > 0 ? labels[i - w] : 0;
                nbr[3] = x < w - 1 && y > 0 ? labels[i - w + 1] : 0;
                for (int k = 0; k < 4; k++)
                {
                    if (nbr[k] != 0)
                    {
                        int r = Root(parent, nbr[k]);
                        best = best == 0 ? r : Math.Min(best, r);
                    }
                }

                if (best == 0)
                {
                    parent.Add(next);
                    labels[i] = next++;
                    continue;
                }

                labels[i] = best;
                for (int k = 0; k < 4; k++)
                {
                    if (nbr[k] != 0)
                    {
                        int r = Root(parent, nbr[k]);
                        if (r != best)
                        {
                            parent[r] = best;
                        }
                    }
                }
            }
        }

        var map = new Dictionary<int, Blob>();
        var acc = new Dictionary<int, (int minX, int minY, int maxX, int maxY)>();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (labels[i] == 0)
                {
                    continue;
                }

                int r = Root(parent, labels[i]);
                labels[i] = r;
                if (!map.TryGetValue(r, out Blob? b))
                {
                    b = new Blob { Label = r };
                    map[r] = b;
                    acc[r] = (x, y, x, y);
                }

                b.Area++;
                b.SumX += x;
                b.SumY += y;
                var a = acc[r];
                acc[r] = (Math.Min(a.minX, x), Math.Min(a.minY, y), Math.Max(a.maxX, x), Math.Max(a.maxY, y));
            }
        }

        var result = new List<Blob>(map.Count);
        foreach (var kv in map)
        {
            var a = acc[kv.Key];
            kv.Value.Bounds = ImageRect.FromBounds(a.minX, a.minY, a.maxX + 1, a.maxY + 1);
            if (kv.Value.Area >= minArea)
            {
                result.Add(kv.Value);
            }
        }

        result.Sort((p, q) => p.Bounds.X != q.Bounds.X ? p.Bounds.X.CompareTo(q.Bounds.X) : p.Bounds.Y.CompareTo(q.Bounds.Y));
        return result;
    }

    private static int Root(List<int> parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }

        return i;
    }
}
