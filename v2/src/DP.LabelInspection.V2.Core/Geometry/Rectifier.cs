using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Geometry;

/// <summary>矫正结果。失败时 <see cref="Gray"/> 为空，<see cref="Message"/> 说明原因。</summary>
public sealed class RectifyResult
{
    public GrayImage? Gray { get; init; }

    public ColorImage? Color { get; init; }

    /// <summary>原图中的标签四角（左上、右上、右下、左下）。</summary>
    public (double X, double Y)[] Corners { get; init; } = Array.Empty<(double, double)>();

    public string Message { get; init; } = "";

    public bool Ok
    {
        get { return Gray != null; }
    }
}

/// <summary>
/// 几何矫正：
/// <list type="bullet">
/// <item>透视：用纸面掩码得到粗略四角，再沿四条边的法线找纸边的灰度跳变点、稳健拟合直线，四条直线求交得到亚像素四角，
/// 解单应矩阵，把四边形映射到固定尺寸的矩形。</item>
/// <item>柱面：以标签中心为轴，按半径 R 做 x = R·sinθ 的反变换，把弧面展平到固定尺寸。</item>
/// </list>
/// 灰度与彩色图用同一个映射，像素一一对应。
/// </summary>
public static class Rectifier
{
    public static RectifyResult Apply(GrayImage gray, ColorImage? color, RectifySettings s)
    {
        if (s.Mode == ERectifyMode.None)
        {
            return new RectifyResult { Gray = gray, Color = color };
        }

        LabelRegion? region = LabelRegionFinder.Find(gray);
        if (region == null)
        {
            return new RectifyResult { Message = "未找到标签纸面（标签缺失、占满视野或与背景对比度不足），无法矫正" };
        }

        return s.Mode == ERectifyMode.Perspective ? Perspective(gray, color, region, s) : Cylinder(gray, color, region, s);
    }

    // ------------------------------------------------------------------ 透视

    private static RectifyResult Perspective(GrayImage gray, ColorImage? color, LabelRegion region, RectifySettings s)
    {
        (double X, double Y)[]? corners = FindCorners(gray, region);
        if (corners == null)
        {
            return new RectifyResult { Message = "纸面边缘不清晰，找不到四个角，无法透视矫正" };
        }

        double top = Dist(corners[0], corners[1]);
        double bottom = Dist(corners[3], corners[2]);
        double left = Dist(corners[0], corners[3]);
        double right = Dist(corners[1], corners[2]);
        int m = Math.Max(0, s.Margin);
        int w = s.OutputWidth > 0 ? s.OutputWidth : (int)Math.Round((top + bottom) / 2) + 2 * m;
        int h = s.OutputHeight > 0 ? s.OutputHeight : (int)Math.Round((left + right) / 2) + 2 * m;
        if (w < 32 || h < 32 || w > GrayImage.MaxSide || h > GrayImage.MaxSide)
        {
            return new RectifyResult { Message = $"矫正后尺寸异常 {w}x{h}" };
        }

        // 目标矩形（留边距）→ 原图四边形：求目标到原图的单应矩阵，逐像素反向采样。
        var dst = new (double X, double Y)[] { (m, m), (w - 1 - m, m), (w - 1 - m, h - 1 - m), (m, h - 1 - m) };
        double[]? H = Homography(dst, corners);
        if (H == null)
        {
            return new RectifyResult { Message = "四角退化（共线），无法透视矫正" };
        }

        (double, double) Map(double x, double y)
        {
            double d = H[6] * x + H[7] * y + 1;
            return ((H[0] * x + H[1] * y + H[2]) / d, (H[3] * x + H[4] * y + H[5]) / d);
        }

        return Warp(gray, color, w, h, Map, corners);
    }

    /// <summary>
    /// 四角：先从纸面块掩码取 x±y 极值（粗），再对每条边沿法线搜纸边跳变点并拟合直线，相邻直线求交。
    /// </summary>
    internal static (double X, double Y)[]? FindCorners(GrayImage gray, LabelRegion region)
    {
        ImageRect b = region.Bounds;
        int step = Math.Max(2, Math.Min(b.Width, b.Height) / 100);
        double minSum = double.MaxValue, maxSum = double.MinValue, minDiff = double.MaxValue, maxDiff = double.MinValue;
        (double, double) tl = default, br = default, bl = default, tr = default;
        int inside = 0;
        for (int y = b.Y; y < b.Bottom; y += step)
        {
            for (int x = b.X; x < b.Right; x += step)
            {
                if (!region.Contains(x, y))
                {
                    continue;
                }

                inside++;
                double sum = x + y;
                double diff = x - y;
                if (sum < minSum) { minSum = sum; tl = (x, y); }
                if (sum > maxSum) { maxSum = sum; br = (x, y); }
                if (diff < minDiff) { minDiff = diff; bl = (x, y); }
                if (diff > maxDiff) { maxDiff = diff; tr = (x, y); }
            }
        }

        if (inside < 16)
        {
            return null;
        }

        var coarse = new[] { tl, tr, br, bl };
        // 纸面掩码向内收缩过（避开纸边），搜索范围要覆盖收缩量。
        int reach = Math.Max(12, Math.Min(b.Width, b.Height) / 12);
        var lines = new (double A, double B, double C)?[4];
        for (int side = 0; side < 4; side++)
        {
            lines[side] = FitEdge(gray, coarse[side], coarse[(side + 1) % 4], reach);
        }

        if (lines.Any(l => l == null))
        {
            return null;
        }

        var result = new (double X, double Y)[4];
        for (int i = 0; i < 4; i++)
        {
            // 角 i 是边 (i-1) 与边 i 的交点。
            (double, double)? p = Intersect(lines[(i + 3) % 4]!.Value, lines[i]!.Value);
            if (p == null)
            {
                return null;
            }

            result[i] = p.Value;
            if (Dist(result[i], coarse[i]) > reach * 2.5)
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>沿 p→q 这条边取约 40 个点，在外法线方向 ±reach 内找纸面到背景的最大灰度跳变，稳健拟合直线 ax+by=c。</summary>
    private static (double A, double B, double C)? FitEdge(GrayImage g, (double X, double Y) p, (double X, double Y) q, int reach)
    {
        double len = Dist(p, q);
        if (len < 8)
        {
            return null;
        }

        double ux = (q.X - p.X) / len;
        double uy = (q.Y - p.Y) / len;
        // 四角按顺时针排列（图像坐标 y 向下），外法线 = 方向向量逆时针转 90°。
        double nx = uy;
        double ny = -ux;
        var pts = new List<(double X, double Y)>();
        const int samples = 40;
        for (int k = 0; k < samples; k++)
        {
            double t = 0.15 + 0.7 * k / (samples - 1);
            double cx = p.X + (q.X - p.X) * t;
            double cy = p.Y + (q.Y - p.Y) * t;
            // 纸面比背景亮（纸面定位就是按亮区域找的）：取“内亮外暗”的跳变。
            // 靠边的文字也会产生同向跳变，所以不取最大者，而取不小于最大跳变 60% 的最外侧位置。
            var jumps = new double[reach + reach / 3 + 1];
            double best = 0;
            for (int d = -reach / 3; d <= reach; d++)
            {
                double inner = 0;
                double outer = 0;
                for (int j = 1; j <= 2; j++)
                {
                    inner += g.Sample(cx + nx * (d - j), cy + ny * (d - j));
                    outer += g.Sample(cx + nx * (d + j), cy + ny * (d + j));
                }

                double jump = inner - outer;
                jumps[d + reach / 3] = jump;
                best = Math.Max(best, jump);
            }

            double bestD = double.NaN;
            for (int d = reach; d >= -reach / 3; d--)
            {
                double jump = jumps[d + reach / 3];
                if (jump >= 0.6 * best && jump > 0)
                {
                    // 在该跳变附近取局部最大，得到更准的边缘位置。
                    int peak = d;
                    while (peak - 1 >= -reach / 3 && jumps[peak - 1 + reach / 3] > jumps[peak + reach / 3])
                    {
                        peak--;
                    }

                    bestD = peak;
                    break;
                }
            }

            if (best >= 2 * 12 && !double.IsNaN(bestD))
            {
                pts.Add((cx + nx * bestD, cy + ny * bestD));
            }
        }

        if (pts.Count < samples / 3)
        {
            return null;
        }

        (double A, double B, double C) line = FitLine(pts);
        for (int iter = 0; iter < 2; iter++)
        {
            double[] res = pts.Select(pt => Math.Abs(line.A * pt.X + line.B * pt.Y - line.C)).ToArray();
            double tol = Math.Max(1.0, 2.5 * ImageOps.Median(res.ToArray()));
            var kept = pts.Where((pt, i) => res[i] <= tol).ToList();
            if (kept.Count < samples / 4)
            {
                break;
            }

            pts = kept;
            line = FitLine(pts);
        }

        return line;
    }

    /// <summary>总体最小二乘直线（主成分方向）：ax + by = c，(a,b) 为单位法向。</summary>
    private static (double A, double B, double C) FitLine(List<(double X, double Y)> pts)
    {
        double mx = pts.Average(p => p.X);
        double my = pts.Average(p => p.Y);
        double sxx = 0, syy = 0, sxy = 0;
        foreach ((double x, double y) in pts)
        {
            sxx += (x - mx) * (x - mx);
            syy += (y - my) * (y - my);
            sxy += (x - mx) * (y - my);
        }

        double angle = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
        double a = -Math.Sin(angle);
        double b = Math.Cos(angle);
        return (a, b, a * mx + b * my);
    }

    private static (double X, double Y)? Intersect((double A, double B, double C) l1, (double A, double B, double C) l2)
    {
        double det = l1.A * l2.B - l2.A * l1.B;
        if (Math.Abs(det) < 1e-6)
        {
            return null;
        }

        return ((l1.C * l2.B - l2.C * l1.B) / det, (l1.A * l2.C - l2.A * l1.C) / det);
    }

    /// <summary>四点对求单应矩阵 H（h33 = 1），把 src 映射到 dst。</summary>
    internal static double[]? Homography((double X, double Y)[] src, (double X, double Y)[] dst)
    {
        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            (double x, double y) = src[i];
            (double u, double v) = dst[i];
            int r = 2 * i;
            a[r, 0] = x; a[r, 1] = y; a[r, 2] = 1; a[r, 6] = -u * x; a[r, 7] = -u * y; a[r, 8] = u;
            a[r + 1, 3] = x; a[r + 1, 4] = y; a[r + 1, 5] = 1; a[r + 1, 6] = -v * x; a[r + 1, 7] = -v * y; a[r + 1, 8] = v;
        }

        // 高斯消元（列主元）。
        for (int c = 0; c < 8; c++)
        {
            int piv = c;
            for (int r = c + 1; r < 8; r++)
            {
                if (Math.Abs(a[r, c]) > Math.Abs(a[piv, c]))
                {
                    piv = r;
                }
            }

            if (Math.Abs(a[piv, c]) < 1e-12)
            {
                return null;
            }

            if (piv != c)
            {
                for (int k = 0; k < 9; k++)
                {
                    (a[c, k], a[piv, k]) = (a[piv, k], a[c, k]);
                }
            }

            for (int r = 0; r < 8; r++)
            {
                if (r == c)
                {
                    continue;
                }

                double f = a[r, c] / a[c, c];
                for (int k = c; k < 9; k++)
                {
                    a[r, k] -= f * a[c, k];
                }
            }
        }

        var h = new double[8];
        for (int i = 0; i < 8; i++)
        {
            h[i] = a[i, 8] / a[i, i];
        }

        return h;
    }

    // ------------------------------------------------------------------ 柱面

    private static RectifyResult Cylinder(GrayImage gray, ColorImage? color, LabelRegion region, RectifySettings s)
    {
        // 正对圆柱拍摄时标签四条边在图上仍是直线（两条直边 + 两条被压缩的边）：用与透视相同的纸边拟合求外接框；
        // 拟合失败时退回纸面掩码外接框并向外放一点（掩码向内收缩过）。
        ImageRect b;
        (double X, double Y)[]? fitted = FindCorners(gray, region);
        if (fitted != null)
        {
            int x0 = (int)Math.Floor(fitted.Min(p => p.X));
            int y0 = (int)Math.Floor(fitted.Min(p => p.Y));
            int x1 = (int)Math.Ceiling(fitted.Max(p => p.X));
            int y1 = (int)Math.Ceiling(fitted.Max(p => p.Y));
            b = ImageRect.FromBounds(x0, y0, x1 + 1, y1 + 1).ClampTo(gray.Width, gray.Height);
        }
        else
        {
            b = region.Bounds;
            int grow = Math.Max(4, Math.Min(b.Width, b.Height) / 40);
            b = b.Inflate(grow, grow).ClampTo(gray.Width, gray.Height);
        }
        bool vertical = s.Axis == ECylinderAxis.Vertical;
        double span = vertical ? b.Width : b.Height;
        double along = vertical ? b.Height : b.Width;
        double radius = s.CylinderRadius > 0 ? s.CylinderRadius : span * 0.6;
        if (radius <= span / 2 + 1)
        {
            return new RectifyResult { Message = $"圆柱半径 {radius:F0}px 小于标签可见宽度的一半（{span / 2:F0}px），请调大半径" };
        }

        double center = vertical ? b.X + b.Width / 2.0 : b.Y + b.Height / 2.0;
        double start = vertical ? b.X : b.Y;
        double t1 = Math.Asin((start - center) / radius);
        double t2 = Math.Asin((start + span - center) / radius);
        double arc = radius * (t2 - t1);
        int m = Math.Max(0, s.Margin);
        int outSpan = (int)Math.Round(arc);
        int outAlong = (int)Math.Round(along);
        int w = s.OutputWidth > 0 ? s.OutputWidth : (vertical ? outSpan : outAlong) + 2 * m;
        int h = s.OutputHeight > 0 ? s.OutputHeight : (vertical ? outAlong : outSpan) + 2 * m;
        if (w < 32 || h < 32 || w > GrayImage.MaxSide || h > GrayImage.MaxSide)
        {
            return new RectifyResult { Message = $"展开后尺寸异常 {w}x{h}" };
        }

        double innerW = Math.Max(1, w - 2 * m - 1);
        double innerH = Math.Max(1, h - 2 * m - 1);
        (double, double) Map(double x, double y)
        {
            double fx = (x - m) / innerW;
            double fy = (y - m) / innerH;
            if (vertical)
            {
                double th = t1 + fx * (t2 - t1);
                return (center + radius * Math.Sin(th), b.Y + fy * (b.Height - 1));
            }

            double tv = t1 + fy * (t2 - t1);
            return (b.X + fx * (b.Width - 1), center + radius * Math.Sin(tv));
        }

        var corners = new (double, double)[] { (b.X, b.Y), (b.Right, b.Y), (b.Right, b.Bottom), (b.X, b.Bottom) };
        return Warp(gray, color, w, h, Map, corners);
    }

    // ------------------------------------------------------------------ 公共

    private static RectifyResult Warp(GrayImage gray, ColorImage? color, int w, int h, Func<double, double, (double X, double Y)> map, (double X, double Y)[] corners)
    {
        var g = new byte[w * h];
        byte[]? c = color == null ? null : new byte[w * h * 3];
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                (double sx, double sy) = map(x, y);
                int i = y * w + x;
                g[i] = (byte)Math.Clamp((int)Math.Round(gray.Sample(sx, sy)), 0, 255);
                if (c != null)
                {
                    for (int ch = 0; ch < 3; ch++)
                    {
                        c[i * 3 + ch] = (byte)Math.Clamp((int)Math.Round(color!.Sample(sx, sy, ch)), 0, 255);
                    }
                }
            }
        });
        return new RectifyResult
        {
            Gray = new GrayImage(w, h, g),
            Color = c == null ? null : new ColorImage(w, h, c),
            Corners = corners,
        };
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
