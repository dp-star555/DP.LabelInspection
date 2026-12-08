using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 不依赖译码的二维码结构识别：读不出的（褪色、污损）二维码也要按二维码分区并判 NG，而不是当成普通图形放过。
/// QR：角上的定位图形（行列方向都是 1:1:3:1:1 的黑白比例）；DataMatrix：两条相邻实线边 + 两条相邻黑白交替的时钟边。
/// </summary>
public static class MatrixStructure
{
    /// <summary>返回 <see cref="EZoneKind.QrCode"/>、<see cref="EZoneKind.DataMatrix"/> 或 null（不像二维码）。</summary>
    public static EZoneKind? Classify(GrayImage image, ImageRect rect)
    {
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        if (r.Width < 16 || r.Height < 16)
        {
            return null;
        }

        double aspect = (double)r.Width / r.Height;
        if (aspect < 0.6 || aspect > 1.7)
        {
            return null;
        }

        GrayImage crop = image.Crop(r);
        BinaryMask dark = Thresholding.Global(crop, Thresholding.Otsu(Thresholding.Histogram(crop)));
        if (CountFinderCorners(dark) >= 2)
        {
            return EZoneKind.QrCode;
        }

        // 褪色/缺墨时定位图形里是碎点：先做小半径均值平滑把碎点连回模块，再找一次。
        GrayImage smooth = BoxBlur(crop, Math.Max(1, Math.Min(r.Width, r.Height) / 80));
        BinaryMask darkSmooth = Thresholding.Global(smooth, Thresholding.Otsu(Thresholding.Histogram(smooth)));
        if (CountFinderCorners(darkSmooth) >= 2)
        {
            return EZoneKind.QrCode;
        }

        if (aspect > 0.8 && aspect < 1.25 && LooksLikeDataMatrix(dark))
        {
            return EZoneKind.DataMatrix;
        }

        return null;
    }

    private static GrayImage BoxBlur(GrayImage src, int radius)
    {
        int w = src.Width;
        int h = src.Height;
        var integral = new long[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long row = 0;
            for (int x = 0; x < w; x++)
            {
                row += src.Pixels[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + row;
            }
        }

        var dst = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - radius);
            int y1 = Math.Min(h, y + radius + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - radius);
                int x1 = Math.Min(w, x + radius + 1);
                long sum = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1] - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                dst[y * w + x] = (byte)(sum / ((x1 - x0) * (y1 - y0)));
            }
        }

        return new GrayImage(w, h, dst);
    }

    /// <summary>有定位图形的角的个数（左上/右上/左下/右下各算一个）。</summary>
    internal static int CountFinderCorners(BinaryMask dark)
    {
        int w = dark.Width;
        int h = dark.Height;
        var corners = new HashSet<int>();
        for (int y = 0; y < h; y++)
        {
            foreach ((int cx, double unit) in FindPattern(i => dark[i, y], w))
            {
                // 竖直方向在同一中心处也必须是 1:1:3:1:1，且中心大致在行上。
                foreach ((int cy, double vu) in FindPattern(i => dark[cx, i], h))
                {
                    if (Math.Abs(cy - y) <= unit * 1.5 && Math.Abs(vu - unit) <= unit * 0.5)
                    {
                        bool left = cx < w * 0.35;
                        bool right = cx > w * 0.65;
                        bool top = cy < h * 0.35;
                        bool bottom = cy > h * 0.65;
                        if ((left || right) && (top || bottom))
                        {
                            corners.Add((top ? 0 : 2) + (left ? 0 : 1));
                        }
                    }
                }
            }
        }

        return corners.Count;
    }

    /// <summary>一条扫描线上所有 黑-白-黑(3)-白-黑 的 1:1:3:1:1 段：返回中心坐标与单位模块宽。</summary>
    private static IEnumerable<(int Center, double Unit)> FindPattern(Func<int, bool> at, int length)
    {
        var runs = new List<(bool Dark, int Start, int Len)>();
        int s = 0;
        for (int i = 1; i <= length; i++)
        {
            if (i == length || at(i) != at(s))
            {
                runs.Add((at(s), s, i - s));
                s = i;
            }
        }

        for (int k = 0; k + 4 < runs.Count; k++)
        {
            if (!runs[k].Dark)
            {
                continue;
            }

            int total = runs[k].Len + runs[k + 1].Len + runs[k + 2].Len + runs[k + 3].Len + runs[k + 4].Len;
            double u = total / 7.0;
            if (u < 1.5)
            {
                continue;
            }

            bool Near(int len, double expect)
            {
                return Math.Abs(len - expect * u) <= Math.Max(1.0, expect * u * 0.5);
            }

            if (Near(runs[k].Len, 1) && Near(runs[k + 1].Len, 1) && Near(runs[k + 2].Len, 3) && Near(runs[k + 3].Len, 1) && Near(runs[k + 4].Len, 1))
            {
                yield return (runs[k + 2].Start + runs[k + 2].Len / 2, u);
            }
        }
    }

    /// <summary>
    /// DataMatrix 的 L 形实线边与时钟边：收紧到墨迹外框后，四条边各取一条细带，
    /// 相邻两条几乎全黑、另两条黑白交替（跳变足够多、黑占比居中）。
    /// </summary>
    internal static bool LooksLikeDataMatrix(BinaryMask dark)
    {
        int minX = dark.Width;
        int minY = dark.Height;
        int maxX = -1;
        int maxY = -1;
        for (int y = 0; y < dark.Height; y++)
        {
            for (int x = 0; x < dark.Width; x++)
            {
                if (dark[x, y])
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        if (maxX - minX < 12 || maxY - minY < 12)
        {
            return false;
        }

        // 每条边取离外框 1px 的扫描线（避开外框上抗锯齿的一行）。
        int inset = Math.Max(1, (maxX - minX) / 60);
        (double Fill, int Trans) Side(Func<int, bool> at, int from, int to)
        {
            int dk = 0;
            int trans = 0;
            bool prev = at(from);
            for (int i = from; i <= to; i++)
            {
                bool v = at(i);
                if (v)
                {
                    dk++;
                }

                if (v != prev)
                {
                    trans++;
                }

                prev = v;
            }

            return ((double)dk / (to - from + 1), trans);
        }

        var sides = new[]
        {
            Side(i => dark[minX + inset, i], minY, maxY),
            Side(i => dark[i, minY + inset], minX, maxX),
            Side(i => dark[maxX - inset, i], minY, maxY),
            Side(i => dark[i, maxY - inset], minX, maxX),
        };

        bool Solid((double Fill, int Trans) s)
        {
            return s.Fill > 0.85;
        }

        bool Clock((double Fill, int Trans) s)
        {
            return s.Trans >= 6 && s.Fill > 0.3 && s.Fill < 0.75;
        }

        for (int k = 0; k < 4; k++)
        {
            // 相邻两边（k, k+1）实线，对面两边（k+2, k+3）时钟。
            if (Solid(sides[k]) && Solid(sides[(k + 1) % 4]) && Clock(sides[(k + 2) % 4]) && Clock(sides[(k + 3) % 4]))
            {
                return true;
            }
        }

        return false;
    }
}
