using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// QR 模块网格：由三个寻像图形中心建立仿射网格；给出右下校正图形中心（版本 ≥2）时改用四点单应，
/// 相机没正对（透视）时模块中心仍落在模块上。
/// </summary>
internal sealed class QrGrid
{
    private readonly GrayImage _image;
    private readonly (double X, double Y) _origin;
    private readonly (double X, double Y) _u;
    private readonly (double X, double Y) _v;
    private readonly int _dim;
    private readonly GradingProfile _p;
    private readonly double[]? _h;

    public QrGrid(GrayImage image, (double X, double Y) tl, (double X, double Y) tr, (double X, double Y) bl, int dim, GradingProfile profile, (double X, double Y)? align = null)
        : this(image, tl, tr, bl, dim, profile)
    {
        if (align.HasValue && dim >= 25)
        {
            // 模块坐标（以模块边长为单位，左上角为 0）：寻像中心 3.5，右下校正图形中心 dim-6.5。
            _h = DP.LabelInspection.V2.Geometry.Rectifier.Homography(
                new (double, double)[] { (3.5, 3.5), (dim - 3.5, 3.5), (3.5, dim - 3.5), (dim - 6.5, dim - 6.5) },
                new[] { tl, tr, bl, align.Value });
        }
    }

    private QrGrid(GrayImage image, (double X, double Y) tl, (double X, double Y) tr, (double X, double Y) bl, int dim, GradingProfile profile)
    {
        _p = profile;
        _image = image;
        _dim = dim;
        double n = dim - 7;
        _u = ((tr.X - tl.X) / n, (tr.Y - tl.Y) / n);
        _v = ((bl.X - tl.X) / n, (bl.Y - tl.Y) / n);
        // 寻像图形中心位于模块 (3,3) 的中心即 3.5 模块处。
        _origin = (tl.X - 3.5 * _u.X - 3.5 * _v.X, tl.Y - 3.5 * _u.Y - 3.5 * _v.Y);
        ModuleSize = (Math.Sqrt(_u.X * _u.X + _u.Y * _u.Y) + Math.Sqrt(_v.X * _v.X + _v.Y * _v.Y)) / 2;
    }

    public double ModuleSize { get; }

    public bool IsProjective
    {
        get { return _h != null; }
    }

    /// <summary>模块坐标（fc, fr，单位模块，左上角 0）→ 图像坐标。</summary>
    public (double X, double Y) Map(double fc, double fr)
    {
        if (_h != null)
        {
            double d = _h[6] * fc + _h[7] * fr + 1;
            return ((_h[0] * fc + _h[1] * fr + _h[2]) / d, (_h[3] * fc + _h[4] * fr + _h[5]) / d);
        }

        return (_origin.X + fc * _u.X + fr * _v.X, _origin.Y + fc * _u.Y + fr * _v.Y);
    }

    public (double X, double Y) ModuleCenter(int c, int r)
    {
        return Map(c + 0.5, r + 0.5);
    }

    /// <summary>
    /// 三个寻像图形的外框宽、高（像素）：沿模块行/列从分隔符（≥1 模块空白）向外环扫描外缘，各取中位数。
    /// 打印缺陷（如横向压缩）对三个寻像图形影响相同，同一方向上大小不一只能来自透视。测不到时返回 null。
    /// </summary>
    public (double Width, double Height)[]? FinderSizes(double grayThreshold)
    {
        var sizes = new (double Width, double Height)[3];
        int k = 0;
        foreach ((int ox, int oy) in new[] { (0, 0), (_dim - 7, 0), (0, _dim - 7) })
        {
            var widths = new List<double>();
            var heights = new List<double>();
            for (int i = 1; i <= 5; i++)
            {
                double along = i + 0.5;
                // 水平：第 oy+i 行；竖直：第 ox+i 列。
                double? a = EdgeAt(t => Map(ox - 0.6 + t, oy + along), grayThreshold);
                double? b = EdgeAt(t => Map(ox + 7.6 - t, oy + along), grayThreshold);
                if (a.HasValue && b.HasValue)
                {
                    widths.Add(Dist(Map(ox - 0.6 + a.Value, oy + along), Map(ox + 7.6 - b.Value, oy + along)));
                }

                a = EdgeAt(t => Map(ox + along, oy - 0.6 + t), grayThreshold);
                b = EdgeAt(t => Map(ox + along, oy + 7.6 - t), grayThreshold);
                if (a.HasValue && b.HasValue)
                {
                    heights.Add(Dist(Map(ox + along, oy - 0.6 + a.Value), Map(ox + along, oy + 7.6 - b.Value)));
                }
            }

            if (widths.Count < 3 || heights.Count < 3)
            {
                return null;
            }

            widths.Sort();
            heights.Sort();
            sizes[k++] = (widths[widths.Count / 2], heights[heights.Count / 2]);
        }

        return sizes;
    }

    /// <summary>沿 t ∈ [0, 1.2] 模块扫描，返回第一次由亮变暗的亚模块位置；起点就暗时返回 null。</summary>
    private double? EdgeAt(Func<double, (double X, double Y)> at, double threshold)
    {
        int steps = Math.Max(8, (int)Math.Ceiling(ModuleSize * 4));
        (double X, double Y) p0 = at(0);
        double g0 = _image.Sample(p0.X, p0.Y);
        if (g0 < threshold)
        {
            return null;
        }

        for (int i = 1; i <= steps; i++)
        {
            double t = 1.2 * i / steps;
            (double X, double Y) p = at(t);
            double g = _image.Sample(p.X, p.Y);
            if (g < threshold)
            {
                double tPrev = 1.2 * (i - 1) / steps;
                return tPrev + (t - tPrev) * (g0 - threshold) / Math.Max(1e-6, g0 - g);
            }

            g0 = g;
        }

        return null;
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b)
    {
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }

    /// <summary>模块中心 ±0.25 模块内 3×3 采样的平均反射率（%）。</summary>
    public double SampleModule(int c, int r)
    {
        double sum = 0;
        for (int j = -1; j <= 1; j++)
        {
            for (int i = -1; i <= 1; i++)
            {
                (double x, double y) = Map(c + 0.5 + 0.25 * i, r + 0.5 + 0.25 * j);
                sum += _image.Sample(x, y);
            }
        }

        return _p.Reflectance(sum / 9);
    }

    /// <summary>时序图形交替一致率，用于确定版本尺寸。</summary>
    public double TimingScore()
    {
        int n = 0;
        int ok = 0;
        double lo = double.MaxValue;
        double hi = double.MinValue;
        for (int i = 0; i < 7; i++)
        {
            double v = SampleModule(i, 0);
            lo = Math.Min(lo, v);
            hi = Math.Max(hi, v);
            double w = SampleModule(i, 1);
            lo = Math.Min(lo, w);
            hi = Math.Max(hi, w);
        }

        double gt = (lo + hi) / 2;
        for (int i = 8; i < _dim - 8; i++)
        {
            bool expectedDark = i % 2 == 0;
            n += 2;
            if ((SampleModule(i, 6) < gt) == expectedDark)
            {
                ok++;
            }

            if ((SampleModule(6, i) < gt) == expectedDark)
            {
                ok++;
            }
        }

        // 右上、左下寻像图形也必须在该尺寸下成立（防止取到 2 倍或一半尺寸）。
        foreach ((int ox, int oy) in new[] { (_dim - 7, 0), (0, _dim - 7) })
        {
            for (int dy = 0; dy < 7; dy++)
            {
                for (int dx = 0; dx < 7; dx++)
                {
                    bool ring = dx == 0 || dx == 6 || dy == 0 || dy == 6;
                    bool gap = !ring && (dx == 1 || dx == 5 || dy == 1 || dy == 5);
                    bool expectedDark = !gap;
                    n++;
                    if ((SampleModule(ox + dx, oy + dy) < gt) == expectedDark)
                    {
                        ok++;
                    }
                }
            }
        }

        return n == 0 ? 0 : (double)ok / n;
    }

    /// <summary>码区域内暗像素比例。</summary>
    public double InkPixelFraction(double gtPercent)
    {
        int step = Math.Max(1, (int)(ModuleSize / 4));
        int dark = 0;
        int total = 0;
        for (double fr = 0; fr < _dim; fr += 1.0 / Math.Max(2, ModuleSize / step))
        {
            for (double fc = 0; fc < _dim; fc += 1.0 / Math.Max(2, ModuleSize / step))
            {
                (double x, double y) = Map(fc, fr);
                if (x < 0 || y < 0 || x >= _image.Width || y >= _image.Height)
                {
                    continue;
                }

                total++;
                if (_p.Reflectance(_image.Sample(x, y)) < gtPercent)
                {
                    dark++;
                }
            }
        }

        return total == 0 ? 0 : (double)dark / total;
    }
}
