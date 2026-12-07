using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// DataMatrix(ECC200) 模块网格：在符号外接框内识别 L 形实线边（两条相邻的实心边）与时钟边（交替边），
/// 支持 0/90/180/270° 摆放，由时钟边的跳变数得到行列模块数。假设符号近似轴对齐（标签打印的常见情况）。
/// 标准坐标：列 c 自左向右、行 r 自上向下，L 实线位于 c=0 与 r=rows-1。
/// </summary>
public sealed class DataMatrixGrid
{
    private readonly GrayImage _image;
    private readonly (double X, double Y) _tl;
    private readonly (double X, double Y) _du;
    private readonly (double X, double Y) _dv;

    private DataMatrixGrid(GrayImage image, (double X, double Y) tl, (double X, double Y) tr, (double X, double Y) bl)
    {
        _image = image;
        _tl = tl;
        _du = (tr.X - tl.X, tr.Y - tl.Y);
        _dv = (bl.X - tl.X, bl.Y - tl.Y);
    }

    internal int Cols { get; private set; }

    internal int Rows { get; private set; }

    internal ImageRect Bounds { get; private set; }

    internal double ModuleWidth
    {
        get { return Math.Sqrt(_du.X * _du.X + _du.Y * _du.Y) / Cols; }
    }

    internal double ModuleHeight
    {
        get { return Math.Sqrt(_dv.X * _dv.X + _dv.Y * _dv.Y) / Rows; }
    }

    /// <summary>标准坐标 (u,v ∈ [0,1]) → 图像坐标。</summary>
    internal (double X, double Y) Map(double u, double v)
    {
        return (_tl.X + u * _du.X + v * _dv.X, _tl.Y + u * _du.Y + v * _dv.Y);
    }

    internal (double X, double Y) ModuleCenter(int c, int r)
    {
        return Map((c + 0.5) / Cols, (r + 0.5) / Rows);
    }

    /// <summary>模块中心 ±0.25 模块 3×3 采样平均灰度。</summary>
    internal double SampleGray(int c, int r)
    {
        double sum = 0;
        for (int j = -1; j <= 1; j++)
        {
            for (int i = -1; i <= 1; i++)
            {
                (double x, double y) = Map((c + 0.5 + 0.25 * i) / Cols, (r + 0.5 + 0.25 * j) / Rows);
                sum += _image.Sample(x, y);
            }
        }

        return sum / 9;
    }

    /// <summary>沿时钟边（标准坐标）的实际边缘位置与理想网格的最大偏差（模块）。</summary>
    internal double ClockEdgeDeviation(double threshold)
    {
        double worst = 0;
        // 顶边时钟：v 在第 0 行中部，沿 u 方向扫描
        worst = Math.Max(worst, EdgeDeviation(u => Map(u, 0.5 / Rows), Cols, threshold));
        // 右边时钟：u 在最后一列中部，沿 v 方向扫描
        worst = Math.Max(worst, EdgeDeviation(v => Map((Cols - 0.5) / Cols, v), Rows, threshold));
        return worst;
    }

    private double EdgeDeviation(Func<double, (double X, double Y)> along, int modules, double threshold)
    {
        int samples = modules * 12;
        bool prev = _image.Sample(along(0.5 / samples).X, along(0.5 / samples).Y) < threshold;
        double worst = 0;
        for (int i = 1; i < samples; i++)
        {
            double t = (i + 0.5) / samples;
            (double x, double y) = along(t);
            bool cur = _image.Sample(x, y) < threshold;
            if (cur != prev)
            {
                double pos = t * modules;
                double dev = Math.Abs(pos - Math.Round(pos));
                worst = Math.Max(worst, dev);
            }

            prev = cur;
        }

        return worst;
    }

    /// <summary>
    /// 在区域内定位 DataMatrix 符号（L 形边 + 时钟边），返回符号外接框与模块尺寸。
    /// 供读码适配器在通用检测器失败时裁出“纯符号”再译码。
    /// </summary>
    public static bool TryLocate(GrayImage image, ImageRect searchRect, out ImageRect bounds, out double moduleSize)
    {
        DataMatrixGrid? g = TryBuild(image, searchRect, out _);
        bounds = g?.Bounds ?? default;
        moduleSize = g == null ? 0 : (g.ModuleWidth + g.ModuleHeight) / 2;
        return g != null;
    }

    internal static DataMatrixGrid? TryBuild(GrayImage image, ImageRect searchRect, out string? failure)
    {
        failure = null;
        ImageRect area = searchRect.ClampTo(image.Width, image.Height);
        if (area.Width < 10 || area.Height < 10)
        {
            failure = "区域过小";
            return null;
        }

        GrayImage crop = image.Crop(area);
        int otsu = Thresholding.Otsu(Thresholding.Histogram(crop));
        BinaryMask ink = Thresholding.Global(crop, otsu);
        // 浮点采样阈值取 Otsu+0.5，与二值化（≤Otsu 为墨）一致。
        double t = otsu + 0.5;
        List<Blob> blobs = ConnectedComponents.Find(ink, 3);
        if (blobs.Count == 0)
        {
            failure = "无墨迹";
            return null;
        }

        // 以最大连通域（L 形实线边总在其中）为种子，并入相邻块得到符号外接框。
        ImageRect box = blobs.OrderByDescending(b => b.Area).First().Bounds;
        bool grown = true;
        var used = new HashSet<Blob>();
        while (grown)
        {
            grown = false;
            foreach (Blob b in blobs)
            {
                if (!used.Contains(b) && b.Bounds.Intersect(box.Inflate(2, 2)).Area > 0)
                {
                    used.Add(b);
                    box = box.Union(b.Bounds);
                    grown = true;
                }
            }
        }

        double x0 = area.X + box.X;
        double y0 = area.Y + box.Y;
        double x1 = area.X + box.Right;
        double y1 = area.Y + box.Bottom;
        double inset = 1.0;
        double Solid(Func<double, (double, double)> line)
        {
            int n = 0;
            int dark = 0;
            for (double s = 0.05; s <= 0.95; s += 0.01)
            {
                (double x, double y) = line(s);
                n++;
                if (image.Sample(x, y) < t)
                {
                    dark++;
                }
            }

            return (double)dark / n;
        }

        double left = Solid(s => (x0 + inset, y0 + s * (y1 - y0)));
        double right = Solid(s => (x1 - 1 - inset, y0 + s * (y1 - y0)));
        double top = Solid(s => (x0 + s * (x1 - x0), y0 + inset));
        double bottom = Solid(s => (x0 + s * (x1 - x0), y1 - 1 - inset));
        (double X, double Y) iTL = (x0, y0);
        (double X, double Y) iTR = (x1, y0);
        (double X, double Y) iBL = (x0, y1);
        (double X, double Y) iBR = (x1, y1);
        var corners = new[]
        {
            (score: left + bottom, tl: iTL, tr: iTR, bl: iBL),
            (score: left + top, tl: iTR, tr: iBR, bl: iTL),
            (score: top + right, tl: iBR, tr: iBL, bl: iTR),
            (score: right + bottom, tl: iBL, tr: iTL, bl: iBR),
        };
        var best = corners.OrderByDescending(c => c.score).First();
        if (best.score < 1.7)
        {
            failure = $"未找到 L 形实线边";
            return null;
        }

        var grid = new DataMatrixGrid(image, best.tl, best.tr, best.bl) { Bounds = ImageRect.FromBounds((int)x0, (int)y0, (int)x1, (int)y1) };
        int cols = grid.CountClock(horizontal: true, t);
        int rows = grid.CountClock(horizontal: false, t);
        if (cols < 8 || rows < 8 || cols > 144 || rows > 144)
        {
            failure = $"时钟边模块数无效 {cols}x{rows}";
            return null;
        }

        grid.Cols = cols;
        grid.Rows = rows;
        return grid;
    }

    /// <summary>时钟边计数：先用浅层扫描估计模块尺寸，再取最接近的偶数。</summary>
    private int CountClock(bool horizontal, double threshold)
    {
        double length = horizontal ? Math.Sqrt(_du.X * _du.X + _du.Y * _du.Y) : Math.Sqrt(_dv.X * _dv.X + _dv.Y * _dv.Y);
        double other = horizontal ? Math.Sqrt(_dv.X * _dv.X + _dv.Y * _dv.Y) : Math.Sqrt(_du.X * _du.X + _du.Y * _du.Y);
        int samples = Math.Max(20, (int)(length * 2));
        // 浅层（1.5 像素）扫描：顶边时钟 v≈0，右边时钟 u≈1。
        double depth = 1.5 / Math.Max(1, other);
        var runs = new List<int>();
        bool? prev = null;
        int run = 0;
        for (int i = 0; i < samples; i++)
        {
            double s = (i + 0.5) / samples;
            (double x, double y) = horizontal ? Map(s, depth) : Map(1 - depth, s);
            bool dark = _image.Sample(x, y) < threshold;
            if (prev == null || dark == prev)
            {
                run++;
            }
            else
            {
                runs.Add(run);
                run = 1;
            }

            prev = dark;
        }

        runs.Add(run);
        if (runs.Count < 4)
        {
            return 0;
        }

        // 合并采样到模块边界时产生的过短游程（噪声/亚像素边缘），再按游程数计模块数；取偶数。
        double med = runs.OrderBy(r => r).ElementAt(runs.Count / 2);
        var merged = new List<int>();
        foreach (int r in runs)
        {
            if (merged.Count > 0 && r < 0.4 * med)
            {
                merged[^1] += r;
            }
            else if (merged.Count > 0 && merged[^1] < 0.4 * med)
            {
                merged[^1] += r;
            }
            else
            {
                merged.Add(r);
            }
        }

        runs = merged;
        int count = runs.Count;
        if (count % 2 == 1)
        {
            double median = runs.OrderBy(r => r).ElementAt(runs.Count / 2);
            double estimate = samples / median;
            count = Math.Abs(estimate - (count + 1)) < Math.Abs(estimate - (count - 1)) ? count + 1 : count - 1;
        }

        return count;
    }
}
