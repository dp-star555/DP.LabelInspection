using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 按“沿条方向不变”的结构找一维码区域，不依赖译码、也不依赖条连成完整连通域。
/// 严重褪色/缺墨的条码，条会碎成点状，连通域法（<see cref="BarClusterFinder"/>）找不到；
/// 但把一段条带按行平均后，碎点仍然叠出清楚的条/空剖面，并且上、中、下三段的列剖面高度一致、行剖面平坦。
/// 文字恰好相反：字的上半和下半不一样（相关度低），行剖面起伏大，一行字的明暗起伏次数也远少于条码。
/// 所有阈值都相对图像自身的对比度与尺寸，不针对某种标签。
/// </summary>
public static class StripeRegionFinder
{
    /// <summary>在 <paramref name="area"/> 内找条纹区（竖条与横条两种方向），返回图像坐标的矩形。</summary>
    public static List<ImageRect> Find(GrayImage image, ImageRect area)
    {
        ImageRect a = area.ClampTo(image.Width, image.Height);
        var result = new List<ImageRect>();
        if (a.Width < 48 || a.Height < 48)
        {
            return result;
        }

        GrayImage crop = image.Crop(a);
        double contrast = Contrast(crop);
        if (contrast < 20)
        {
            return result;
        }

        foreach (ImageRect r in FindVertical(crop, contrast))
        {
            result.Add(r.Offset(a.X, a.Y));
        }

        foreach (ImageRect r in FindVertical(ImageOps.Transpose(crop), contrast))
        {
            result.Add(new ImageRect(r.Y + a.X, r.X + a.Y, r.Height, r.Width));
        }

        return result;
    }

    /// <summary>
    /// 估计区域内一维码的平均条/空宽（像素）：沿条的方向平均后，列剖面上明显暗谷数 = 条数，平均元素宽 = 区域宽 / (2 × 条数)。
    /// 用于读不出时提示“图像分辨率不足”。找不到条纹结构时返回 null。
    /// </summary>
    public static double? EstimateElementWidth(GrayImage image, ImageRect rect)
    {
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        if (r.Width < 8 || r.Height < 8)
        {
            return null;
        }

        GrayImage crop = image.Crop(r);
        if (r.Height > r.Width)
        {
            crop = ImageOps.Transpose(crop);
        }

        double contrast = Contrast(crop);
        if (contrast < 20)
        {
            return null;
        }

        int dips = Dips(new ColumnSums(crop).Profile(0, crop.Width, 0, crop.Height), 0.1 * contrast);
        return dips >= 4 ? crop.Width / (2.0 * dips) : null;
    }

    /// <summary>稳健对比度：1%/99% 分位差（抽样；墨迹很少的标签上 5% 分位可能仍是纸面）。</summary>
    private static double Contrast(GrayImage img)
    {
        var hist = new int[256];
        int n = 0;
        for (int i = 0; i < img.Pixels.Length; i += 7)
        {
            hist[img.Pixels[i]]++;
            n++;
        }

        int Pct(double p)
        {
            int target = (int)(n * p);
            int acc = 0;
            for (int v = 0; v < 256; v++)
            {
                acc += hist[v];
                if (acc > target)
                {
                    return v;
                }
            }

            return 255;
        }

        return Pct(0.99) - Pct(0.01);
    }

    /// <summary>按列的纵向前缀和：任意行段的列剖面 O(宽) 取得。</summary>
    private sealed class ColumnSums
    {
        private readonly int[] _sum;
        private readonly int[] _row;
        private readonly int _w;

        public ColumnSums(GrayImage img)
        {
            _w = img.Width;
            _sum = new int[(img.Height + 1) * _w];
            _row = new int[img.Height * (_w + 1)];
            for (int y = 0; y < img.Height; y++)
            {
                int o = y * _w;
                int n = o + _w;
                int ro = y * (_w + 1);
                for (int x = 0; x < _w; x++)
                {
                    _sum[n + x] = _sum[o + x] + img.Pixels[o + x];
                    _row[ro + x + 1] = _row[ro + x] + img.Pixels[o + x];
                }
            }
        }

        /// <summary>矩形内每一行的均值（行前缀和，O(高)）。</summary>
        public double[] RowMeans(ImageRect r)
        {
            var m = new double[r.Height];
            double inv = 1.0 / Math.Max(1, r.Width);
            for (int y = 0; y < r.Height; y++)
            {
                int ro = (r.Y + y) * (_w + 1);
                m[y] = (_row[ro + r.Right] - _row[ro + r.X]) * inv;
            }

            return m;
        }

        /// <summary>行 [y0, y1) 在列 [x0, x1) 上的列均值剖面。</summary>
        public double[] Profile(int x0, int x1, int y0, int y1)
        {
            var p = new double[x1 - x0];
            double inv = 1.0 / Math.Max(1, y1 - y0);
            int a = y0 * _w;
            int b = y1 * _w;
            for (int x = x0; x < x1; x++)
            {
                p[x - x0] = (_sum[b + x] - _sum[a + x]) * inv;
            }

            return p;
        }
    }

    private readonly record struct Stats(double ColumnStd, double RowStd, double SliceCorrelation, int Dips);

    /// <summary>条带统计：列剖面起伏、行剖面起伏、三段列剖面的最小相关、列剖面的明暗起伏次数（起伏 ≥ 对比度 10%）。</summary>
    private static Stats Measure(ColumnSums cs, ImageRect r, double contrast)
    {
        double[] col = cs.Profile(r.X, r.Right, r.Y, r.Bottom);
        double[] rows = cs.RowMeans(r);
        int third = r.Height / 3;
        double corr = 1;
        if (third >= 2)
        {
            double[] s0 = cs.Profile(r.X, r.Right, r.Y, r.Y + third);
            double[] s1 = cs.Profile(r.X, r.Right, r.Y + third, r.Y + 2 * third);
            double[] s2 = cs.Profile(r.X, r.Right, r.Y + 2 * third, r.Bottom);
            corr = Math.Min(Correlation(s0, s1), Math.Min(Correlation(s1, s2), Correlation(s0, s2)));
        }

        return new Stats(StdDev(col) / contrast, StdDev(rows) / contrast, corr, Dips(col, 0.1 * contrast));
    }

    /// <summary>只找竖条；横条由调用方转置后复用。</summary>
    private static List<ImageRect> FindVertical(GrayImage img, double contrast)
    {
        int w = img.Width;
        int h = img.Height;
        int cell = Math.Clamp(Math.Min(w, h) / 40, 10, 48);
        var cs = new ColumnSums(img);
        var candidates = new List<ImageRect>();
        int winW = 2 * cell;
        int step = Math.Max(4, cell / 2);

        // 1. 粗筛：宽 2 格、高 1/2/3 格的窗口，沿条方向一致（三段相关）且行剖面相对平坦；横向连续 ≥ 3 个窗口成为候选条带。
        for (int k = 1; k <= 3; k++)
        {
            int winH = k * cell;
            for (int y = 0; y + winH <= h; y += step)
            {
                int runStart = -1;
                int runEnd = -1;
                int misses = 0;
                for (int x = 0; x + winW <= w + cell; x += cell)
                {
                    bool ok = false;
                    if (x + winW <= w)
                    {
                        Stats s = Measure(cs, new ImageRect(x, y, winW, winH), contrast);
                        ok = s.ColumnStd >= 0.03 && s.RowStd <= 0.6 * s.ColumnStd && s.SliceCorrelation >= 0.5;
                    }

                    if (ok)
                    {
                        if (runStart < 0)
                        {
                            runStart = x;
                        }

                        runEnd = x + winW;
                        misses = 0;
                    }
                    else if (runStart >= 0 && ++misses > 1)
                    {
                        if (runEnd - runStart >= 4 * cell)
                        {
                            candidates.Add(new ImageRect(runStart, y, runEnd - runStart, winH));
                        }

                        runStart = -1;
                        misses = 0;
                    }
                }
            }
        }

        // 2. 合并重叠候选，按列剖面与条带的相关度收紧上下沿，再做整条带的严格校验。
        var result = new List<ImageRect>();
        foreach (ImageRect seed in MergeOverlapping(candidates))
        {
            ImageRect band = RefineVertical(img, cs, seed, cell);
            Stats s = Measure(cs, band, contrast);
            // 条足够多（≥ 12 个明显暗谷）；条长至少是平均条空周期的 3 倍——二维码的一排模块、几行文字转过来看都“太矮”。
            if (band.Height >= cell / 2 && s.SliceCorrelation >= 0.75 && s.Dips >= 12 && s.RowStd <= 0.4 * s.ColumnStd
                && band.Height >= 3.0 * band.Width / s.Dips)
            {
                if (!result.Any(r => r.Intersect(band).Area > 0))
                {
                    result.Add(band);
                }
            }
        }

        return result;
    }

    private static List<ImageRect> MergeOverlapping(List<ImageRect> rects)
    {
        var list = new List<ImageRect>(rects);
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < list.Count && !changed; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (list[i].Intersect(list[j]).Area > 0)
                    {
                        list[i] = list[i].Union(list[j]);
                        list.RemoveAt(j);
                        changed = true;
                        break;
                    }
                }
            }
        }

        return list;
    }

    /// <summary>
    /// 上下沿：以候选的中间段列剖面为参考，逐行（取约 1/4 格的行均值抑制碎点噪声）与参考相关，
    /// 与参考一致的连续行段即条区；人读文字行、框线与参考不相关而被排除。左右沿：条区内列剖面最外侧的明显暗列。
    /// </summary>
    private static ImageRect RefineVertical(GrayImage img, ColumnSums cs, ImageRect seed, int cell)
    {
        int h = img.Height;
        int mid = seed.Y + seed.Height / 2;
        int half = Math.Max(2, Math.Min(seed.Height / 4, cell / 2));
        double[] reference = cs.Profile(seed.X, seed.Right, mid - half, mid + half);
        int band = Math.Max(1, cell / 8);
        bool Fits(int y)
        {
            int y0 = Math.Max(0, y - band);
            int y1 = Math.Min(h, y + band + 1);
            return Correlation(cs.Profile(seed.X, seed.Right, y0, y1), reference) >= 0.5;
        }

        int top = mid;
        int bottom = mid;
        int gapLimit = Math.Max(2, cell / 4);
        int gap = 0;
        for (int y = mid; y >= 0 && gap <= gapLimit; y--)
        {
            if (Fits(y))
            {
                top = y;
                gap = 0;
            }
            else
            {
                gap++;
            }
        }

        gap = 0;
        for (int y = mid; y < h && gap <= gapLimit; y++)
        {
            if (Fits(y))
            {
                bottom = y;
                gap = 0;
            }
            else
            {
                gap++;
            }
        }

        // 左右沿：在条区里找比纸面明显暗的最外侧列（静区是纸面）。
        double[] col = cs.Profile(0, img.Width, top, bottom + 1);
        double paper = Percentile(col, 0.9);
        double darkest = col.Min();
        double cut = paper - 0.25 * (paper - darkest);
        int left = seed.X;
        int right = seed.Right - 1;
        int x0 = Math.Max(0, seed.X - cell);
        int x1 = Math.Min(img.Width - 1, seed.Right + cell);
        while (left > x0 && col[left - 1] < cut)
        {
            left--;
        }

        while (left < right && col[left] >= cut)
        {
            left++;
        }

        while (right < x1 && col[right + 1] < cut)
        {
            right++;
        }

        while (right > left && col[right] >= cut)
        {
            right--;
        }

        return ImageRect.FromBounds(left, top, right + 1, bottom + 1);
    }

    private static double Percentile(double[] values, double p)
    {
        double[] s = (double[])values.Clone();
        Array.Sort(s);
        return s[Math.Clamp((int)(p * (s.Length - 1)), 0, s.Length - 1)];
    }

    private static double StdDev(double[] v)
    {
        double m = v.Average();
        double s = 0;
        foreach (double x in v)
        {
            s += (x - m) * (x - m);
        }

        return Math.Sqrt(s / Math.Max(1, v.Length));
    }

    private static double Correlation(double[] a, double[] b)
    {
        double ma = a.Average();
        double mb = b.Average();
        double sab = 0;
        double saa = 0;
        double sbb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double da = a[i] - ma;
            double db = b[i] - mb;
            sab += da * db;
            saa += da * da;
            sbb += db * db;
        }

        return saa < 1e-9 || sbb < 1e-9 ? 0 : sab / Math.Sqrt(saa * sbb);
    }

    /// <summary>列剖面上的“暗谷”个数（滞回：先降 prom 再升 prom 记一次），即条的个数的粗估。</summary>
    private static int Dips(double[] p, double prom)
    {
        int count = 0;
        int mode = 0;
        double mx = p[0];
        double mn = p[0];
        for (int i = 1; i < p.Length; i++)
        {
            double v = p[i];
            if (mode >= 0)
            {
                mx = Math.Max(mx, v);
                if (mx - v >= prom)
                {
                    mode = -1;
                    mn = v;
                    continue;
                }
            }

            if (mode == -1)
            {
                mn = Math.Min(mn, v);
                if (v - mn >= prom)
                {
                    count++;
                    mode = 1;
                    mx = v;
                }
            }
        }

        return count;
    }
}
