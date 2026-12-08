using System;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Quality;

/// <summary>由三个寻像图形中心建立的 QR 仿射模块网格。</summary>
internal sealed class QrGrid
{
    private readonly GrayImage _image;
    private readonly (double X, double Y) _origin;
    private readonly (double X, double Y) _u;
    private readonly (double X, double Y) _v;
    private readonly int _dim;
    private readonly GradingProfile _p;

    public QrGrid(GrayImage image, (double X, double Y) tl, (double X, double Y) tr, (double X, double Y) bl, int dim, GradingProfile profile)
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

    public (double X, double Y) ModuleCenter(int c, int r)
    {
        double fc = c + 0.5;
        double fr = r + 0.5;
        return (_origin.X + fc * _u.X + fr * _v.X, _origin.Y + fc * _u.Y + fr * _v.Y);
    }

    /// <summary>模块中心 ±0.25 模块内 3×3 采样的平均反射率（%）。</summary>
    public double SampleModule(int c, int r)
    {
        double sum = 0;
        for (int j = -1; j <= 1; j++)
        {
            for (int i = -1; i <= 1; i++)
            {
                double fc = c + 0.5 + 0.25 * i;
                double fr = r + 0.5 + 0.25 * j;
                double x = _origin.X + fc * _u.X + fr * _v.X;
                double y = _origin.Y + fc * _u.Y + fr * _v.Y;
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
                double x = _origin.X + fc * _u.X + fr * _v.X;
                double y = _origin.Y + fc * _u.Y + fr * _v.Y;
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
