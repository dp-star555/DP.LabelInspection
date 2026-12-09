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

    // 由四条外边拟合得到的单应（标准单位方形 → 图像）；为空时用外接框仿射。
    private double[]? _h;
    private (double X, double Y)[]? _quad;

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
        get
        {
            return _quad == null
                ? Math.Sqrt(_du.X * _du.X + _du.Y * _du.Y) / Cols
                : (Dist(_quad[0], _quad[1]) + Dist(_quad[3], _quad[2])) / 2 / Cols;
        }
    }

    internal double ModuleHeight
    {
        get
        {
            return _quad == null
                ? Math.Sqrt(_dv.X * _dv.X + _dv.Y * _dv.Y) / Rows
                : (Dist(_quad[0], _quad[3]) + Dist(_quad[1], _quad[2])) / 2 / Rows;
        }
    }

    /// <summary>
    /// 透视程度：两组对边长度相对差的较大者。打印只会产生平行四边形（压缩、走纸歪斜），
    /// 对边不等长只能来自成像（相机没正对、标签不平）。未拟合到四边时为 0。
    /// </summary>
    internal double Perspective
    {
        get
        {
            if (_quad == null)
            {
                return 0;
            }

            double top = Dist(_quad[0], _quad[1]);
            double bottom = Dist(_quad[3], _quad[2]);
            double left = Dist(_quad[0], _quad[3]);
            double right = Dist(_quad[1], _quad[2]);
            return Math.Max(Math.Abs(top - bottom) / ((top + bottom) / 2), Math.Abs(left - right) / ((left + right) / 2));
        }
    }

    /// <summary>标准坐标 (u,v ∈ [0,1]) → 图像坐标。</summary>
    internal (double X, double Y) Map(double u, double v)
    {
        if (_h != null)
        {
            double d = _h[6] * u + _h[7] * v + 1;
            return ((_h[0] * u + _h[1] * v + _h[2]) / d, (_h[3] * u + _h[4] * v + _h[5]) / d);
        }

        return (_tl.X + u * _du.X + v * _dv.X, _tl.Y + u * _du.Y + v * _dv.Y);
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b)
    {
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }

    /// <summary>
    /// 用符号四条外边细化网格：L 实线边逐行/列取外缘，时钟边只取应为暗的模块外缘，各自稳健拟合直线后求四角，
    /// 以单应代替外接框仿射。可处理小角度旋转与透视；拟合不可靠或与外接框差太多时保留原网格。
    /// </summary>
    private void RefineEdges(double threshold)
    {
        double mu = 1.0 / Cols;
        double mv = 1.0 / Rows;
        double module = (ModuleWidth + ModuleHeight) / 2;
        if (module < 1.5)
        {
            return;
        }

        // 从外（-1.5 模块）向内（+0.8 模块）扫描到第一个暗点，线性插值求亚像素边缘。
        (double X, double Y)? Edge(Func<double, (double X, double Y)> at)
        {
            const double from = -1.5;
            const double to = 0.8;
            int steps = Math.Max(12, (int)Math.Ceiling((to - from) * module * 3));
            (double X, double Y) p0 = at(from);
            double g0 = _image.Sample(p0.X, p0.Y);
            if (g0 < threshold)
            {
                return null;
            }

            for (int i = 1; i <= steps; i++)
            {
                double s = from + (to - from) * i / steps;
                (double X, double Y) p = at(s);
                double g = _image.Sample(p.X, p.Y);
                if (g < threshold)
                {
                    double sPrev = from + (to - from) * (i - 1) / steps;
                    double f = (g0 - threshold) / Math.Max(1e-6, g0 - g);
                    return at(sPrev + f * (s - sPrev));
                }

                g0 = g;
            }

            return null;
        }

        var top = new List<(double X, double Y)>();
        var bottom = new List<(double X, double Y)>();
        var left = new List<(double X, double Y)>();
        var right = new List<(double X, double Y)>();
        for (int c = 0; c < Cols; c++)
        {
            double u = (c + 0.5) * mu;
            // 底边（L 实线）：每列都暗。
            (double X, double Y)? b = Edge(s => Map(u, 1 + s * -mv));
            if (b.HasValue)
            {
                bottom.Add(b.Value);
            }

            // 时钟边每列都扫：亮模块处 +0.8 模块内扫不到暗点（返回空），只有暗模块给出外缘；不依赖列数是否已数对。
            (double X, double Y)? t = Edge(s => Map(u, s * mv));
            if (t.HasValue)
            {
                top.Add(t.Value);
            }
        }

        for (int r = 0; r < Rows; r++)
        {
            double v = (r + 0.5) * mv;
            (double X, double Y)? l = Edge(s => Map(s * mu, v));
            if (l.HasValue)
            {
                left.Add(l.Value);
            }

            (double X, double Y)? rt = Edge(s => Map(1 + s * -mu, v));
            if (rt.HasValue)
            {
                right.Add(rt.Value);
            }
        }

        var lines = new[] { FitLine(top, module), FitLine(right, module), FitLine(bottom, module), FitLine(left, module) };
        if (lines.Any(l => l == null))
        {
            return;
        }

        var quad = new (double X, double Y)?[]
        {
            Intersect(lines[3]!.Value, lines[0]!.Value),
            Intersect(lines[0]!.Value, lines[1]!.Value),
            Intersect(lines[1]!.Value, lines[2]!.Value),
            Intersect(lines[2]!.Value, lines[3]!.Value),
        };
        if (quad.Any(q => q == null))
        {
            return;
        }

        var corners = quad.Select(q => q!.Value).ToArray();
        var old = new[] { Map(0, 0), Map(1, 0), Map(1, 1), Map(0, 1) };
        if (corners.Zip(old, Dist).Any(d => d > 1.5 * module))
        {
            return;
        }

        double[]? h = DP.LabelInspection.V2.Geometry.Rectifier.Homography(new (double, double)[] { (0, 0), (1, 0), (1, 1), (0, 1) }, corners);
        if (h == null)
        {
            return;
        }

        _h = h;
        _quad = corners;
    }

    /// <summary>稳健直线拟合（主轴法）：剔除离初拟合 0.35 模块以上的点后重拟合。返回 ax+by=c（a²+b²=1）。</summary>
    private static (double A, double B, double C)? FitLine(List<(double X, double Y)> pts, double module)
    {
        (double A, double B, double C)? Fit(List<(double X, double Y)> p)
        {
            if (p.Count < 3)
            {
                return null;
            }

            double mx = p.Average(q => q.X);
            double my = p.Average(q => q.Y);
            double sxx = p.Sum(q => (q.X - mx) * (q.X - mx));
            double syy = p.Sum(q => (q.Y - my) * (q.Y - my));
            double sxy = p.Sum(q => (q.X - mx) * (q.Y - my));
            double theta = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
            // 方向 (cos, sin)，法线 (-sin, cos)。
            double a = -Math.Sin(theta);
            double b = Math.Cos(theta);
            return (a, b, a * mx + b * my);
        }

        var line = Fit(pts);
        for (int pass = 0; pass < 2 && line != null; pass++)
        {
            var l = line.Value;
            // 先按中位残差去掉系统偏移，再剔除离群点（缺墨、污点、相邻内容）。
            var res = pts.Select(q => l.A * q.X + l.B * q.Y - l.C).ToList();
            double med = res.OrderBy(v => v).ElementAt(res.Count / 2);
            var kept = pts.Where((q, i) => Math.Abs(res[i] - med) <= 0.35 * module).ToList();
            if (kept.Count < Math.Max(3, pts.Count / 2))
            {
                return null;
            }

            line = Fit(kept);
        }

        return line;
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
        List<Blob> blobs = ConnectedComponents.Find(ink, 3, out int[] labels);
        if (blobs.Count == 0)
        {
            failure = "无墨迹";
            return null;
        }

        // 以最大连通域（L 形实线边总在其中）为种子，并入相邻块得到符号外接框。
        // 时钟边上的孤立模块与内部隔着一个空模块：并块距离按模块尺寸放宽（单模块块的短边，取 25 分位），
        // 否则小模块（≤3px）时最外一行/列会漏掉，网格整体错位。DataMatrix 要求至少 1 模块静区，不会并进旁边的内容。
        double[] sides = blobs.Select(b => (double)Math.Min(b.Bounds.Width, b.Bounds.Height)).OrderBy(v => v).ToArray();
        double moduleGuess = sides[sides.Length / 4];
        int reach = Math.Max(2, (int)Math.Ceiling(1.3 * moduleGuess));
        Blob seed = blobs.OrderByDescending(b => b.Area).First();
        HashSet<Blob> used = Grow(blobs, seed, reach, null);
        // 并块可能把紧贴符号的背景杂点/灰尘也并进来，外接框被撑大、L 边或时钟边错位：
        // 备选是不并“种子外接框以外的小块”（面积 < 2 个模块）的版本。种子含整条 L 边，正常时其外接框就是整个符号。
        double small = 2 * moduleGuess * moduleGuess;
        HashSet<Blob> trimmed = Grow(blobs, seed, reach, b => b.Area < small && b.Bounds.Intersect(seed.Bounds).Area == 0);

        // 候选外接框依次尝试：轴对齐 → 定向（符号有小角度旋转时）→ 去杂点后的轴对齐/定向。
        // L 边得分 ≥ 1.9 且时钟边计数有效的第一个直接采用；否则取有效候选中 L 边得分最高的。
        var candidates = new List<((double X, double Y)[] Grid, (double X, double Y)[] Pixels)>();
        foreach (HashSet<Blob> set in trimmed.Count == used.Count ? new[] { used } : new[] { used, trimmed })
        {
            ImageRect box = set.Select(b => b.Bounds).Aggregate((p, q) => p.Union(q));
            double x0 = area.X + box.X;
            double y0 = area.Y + box.Y;
            double x1 = area.X + box.Right;
            double y1 = area.Y + box.Bottom;
            // Grid 是网格四角（左上取首像素、右下取末像素 +1）；Pixels 是首末像素中心，用于判实线边。
            candidates.Add((new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) }, new[] { (x0, y0), (x1 - 1, y0), (x1 - 1, y1 - 1), (x0, y1 - 1) }));
            double theta = SymbolAngle(ink, labels, set);
            if (Math.Abs(theta) >= 0.3 && OrientedBox(ink, labels, set, area, theta) is { } oriented)
            {
                candidates.Add(oriented);
            }
        }

        // 杂点紧贴符号时外接框会多出一截（时钟边计数随之失败）：再追加各候选“收紧”后的版本。
        foreach (var cand in candidates.ToList())
        {
            if (Tighten(image, cand, t) is { } tight)
            {
                candidates.Add(tight);
            }
        }

        DataMatrixGrid? chosen = null;
        double chosenScore = 0;
        string? lastFailure = null;
        foreach (var cand in candidates)
        {
            var l = BestL(image, cand.Grid, cand.Pixels, t);
            if (l.score < 1.7)
            {
                lastFailure ??= "未找到 L 形实线边";
                continue;
            }

            var g = new DataMatrixGrid(image, l.tl, l.tr, l.bl)
            {
                Bounds = ImageRect.FromBounds(
                    (int)Math.Floor(cand.Grid.Min(p => p.X)),
                    (int)Math.Floor(cand.Grid.Min(p => p.Y)),
                    (int)Math.Ceiling(cand.Grid.Max(p => p.X)),
                    (int)Math.Ceiling(cand.Grid.Max(p => p.Y))),
            };
            int c = g.CountClock(horizontal: true, t);
            int r = g.CountClock(horizontal: false, t);
            if (c < 8 || r < 8 || c > 144 || r > 144)
            {
                lastFailure = $"时钟边模块数无效 {c}x{r}";
                continue;
            }

            g.Cols = c;
            g.Rows = r;
            if (l.score > chosenScore + 1e-9)
            {
                chosen = g;
                chosenScore = l.score;
            }

            if (l.score >= 1.9)
            {
                break;
            }
        }

        if (chosen == null)
        {
            failure = lastFailure ?? "未找到 L 形实线边";
            return null;
        }

        DataMatrixGrid grid = chosen;
        grid.RefineEdges(t);
        if (grid._h != null)
        {
            // 透视下外接框比实际时钟边长，数出的模块数可能偏多：按拟合出的四边重数一次，变了就按新行列数再拟合。
            int c2 = grid.CountClock(horizontal: true, t);
            int r2 = grid.CountClock(horizontal: false, t);
            if (c2 >= 8 && r2 >= 8 && c2 <= 144 && r2 <= 144 && (c2 != grid.Cols || r2 != grid.Rows))
            {
                grid.Cols = c2;
                grid.Rows = r2;
                grid.RefineEdges(t);
            }
        }

        return grid;
    }

    /// <summary>
    /// 收紧矩形候选框：每条边沿法线向内扫到第一个暗点，取深度的 20 分位（实线边几乎处处为 0，
    /// 时钟边约一半为 0；个别凸出的杂点只占少数扫描线）作为该边应内移的距离。都不需要内移时返回 null。
    /// </summary>
    private static ((double X, double Y)[] Grid, (double X, double Y)[] Pixels)? Tighten(
        GrayImage image, ((double X, double Y)[] Grid, (double X, double Y)[] Pixels) cand, double t)
    {
        (double X, double Y)[] p = cand.Pixels;
        (double X, double Y) center = ((p[0].X + p[2].X) / 2, (p[0].Y + p[2].Y) / 2);
        double side = Math.Min(Dist(p[0], p[1]), Dist(p[0], p[3]));
        double maxDepth = Math.Max(2, 0.2 * side);
        var shift = new double[4];
        var normals = new (double X, double Y)[4];
        bool any = false;
        for (int e = 0; e < 4; e++)
        {
            (double X, double Y) a = p[e];
            (double X, double Y) b = p[(e + 1) % 4];
            (double X, double Y) mid = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            double nx = center.X - mid.X;
            double ny = center.Y - mid.Y;
            double nl = Math.Sqrt(nx * nx + ny * ny);
            normals[e] = nl > 0 ? (nx / nl, ny / nl) : (0, 0);
            var depths = new List<double>();
            const int n = 40;
            for (int i = 0; i < n; i++)
            {
                double s = (i + 0.5) / n;
                double x = a.X + s * (b.X - a.X);
                double y = a.Y + s * (b.Y - a.Y);
                for (double d = 0; d <= maxDepth; d += 0.5)
                {
                    if (image.Sample(x + d * normals[e].X, y + d * normals[e].Y) < t)
                    {
                        depths.Add(d);
                        break;
                    }
                }
            }

            if (depths.Count < n / 4)
            {
                return null;
            }

            depths.Sort();
            shift[e] = Math.Floor(depths[depths.Count / 5]);
            any |= shift[e] >= 1;
        }

        if (!any)
        {
            return null;
        }

        // 边 e 连接角 e 与角 e+1：角 k 受边 k（起点）与边 k-1（终点）的内移影响。
        (double X, double Y)[] Move((double X, double Y)[] c)
        {
            var r = new (double X, double Y)[4];
            for (int k = 0; k < 4; k++)
            {
                int prev = (k + 3) % 4;
                r[k] = (c[k].X + shift[k] * normals[k].X + shift[prev] * normals[prev].X,
                        c[k].Y + shift[k] * normals[k].Y + shift[prev] * normals[prev].Y);
            }

            return r;
        }

        return (Move(cand.Grid), Move(cand.Pixels));
    }

    /// <summary>从种子块出发，反复并入与当前外接框（外扩 reach）相交的块；skip 为真的块不并。</summary>
    private static HashSet<Blob> Grow(List<Blob> blobs, Blob seed, int reach, Func<Blob, bool>? skip)
    {
        var used = new HashSet<Blob> { seed };
        ImageRect box = seed.Bounds;
        bool grown = true;
        while (grown)
        {
            grown = false;
            foreach (Blob b in blobs)
            {
                if (!used.Contains(b) && (skip == null || !skip(b)) && b.Bounds.Intersect(box.Inflate(reach, reach)).Area > 0)
                {
                    used.Add(b);
                    box = box.Union(b.Bounds);
                    grown = true;
                }
            }
        }

        return used;
    }

    /// <summary>
    /// 在候选外接框上找 L 形实线边：四个角各对应一种摆放，得分为两条相邻边的暗点比例之和（满分 2）。
    /// 返回得分最高的摆放（网格左上、右上、左下角）。
    /// </summary>
    private static (double score, (double X, double Y) tl, (double X, double Y) tr, (double X, double Y) bl) BestL(
        GrayImage image, (double X, double Y)[] box4, (double X, double Y)[] pix4, double t)
    {
        (double X, double Y) center = ((pix4[0].X + pix4[2].X) / 2, (pix4[0].Y + pix4[2].Y) / 2);
        double side = Math.Min(Dist(pix4[0], pix4[1]), Dist(pix4[0], pix4[3]));
        // 沿边 a→b 采样，向符号内侧偏 1 像素，返回暗点比例；紧贴边缘的杂点/毛刺会把外接框撑出 1–2 像素，
        // 所以再试偏 2、3 像素（不超过边长 10%），取最高。
        double Solid((double X, double Y) a, (double X, double Y) b)
        {
            (double X, double Y) mid = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            double nx = center.X - mid.X;
            double ny = center.Y - mid.Y;
            double nl = Math.Sqrt(nx * nx + ny * ny);
            nx = nl > 0 ? nx / nl : 0;
            ny = nl > 0 ? ny / nl : 0;
            double best = 0;
            for (double inset = 1; inset <= 3 && (inset == 1 || inset <= 0.1 * side); inset++)
            {
                int n = 0;
                int dark = 0;
                for (double s = 0.05; s <= 0.95; s += 0.01)
                {
                    n++;
                    if (image.Sample(a.X + s * (b.X - a.X) + inset * nx, a.Y + s * (b.Y - a.Y) + inset * ny) < t)
                    {
                        dark++;
                    }
                }

                best = Math.Max(best, (double)dark / n);
            }

            return best;
        }

        double left = Solid(pix4[0], pix4[3]);
        double right = Solid(pix4[1], pix4[2]);
        double top = Solid(pix4[0], pix4[1]);
        double bottom = Solid(pix4[3], pix4[2]);
        (double X, double Y) iTL = box4[0];
        (double X, double Y) iTR = box4[1];
        (double X, double Y) iBR = box4[2];
        (double X, double Y) iBL = box4[3];
        var corners = new[]
        {
            (score: left + bottom, tl: iTL, tr: iTR, bl: iBL),
            (score: left + top, tl: iTR, tr: iBR, bl: iTL),
            (score: top + right, tl: iBR, tr: iBL, bl: iTR),
            (score: right + bottom, tl: iBL, tr: iTL, bl: iBR),
        };
        return corners.OrderByDescending(c => c.score).First();
    }

    /// <summary>
    /// 符号的旋转角（度）：已并入符号的墨迹像素的最小面积定向外接框所在角度（±15° 内粗搜 0.5°、再细搜 0.1°）。
    /// L 形实线边让符号外轮廓恰好是个正方形/矩形，最小外接框就沿着模块边。
    /// </summary>
    internal static double SymbolAngle(BinaryMask ink, int[] labels, HashSet<Blob> used)
    {
        var ids = new HashSet<int>(used.Select(b => b.Label));
        var xs = new List<int>();
        var ys = new List<int>();
        for (int y = 0; y < ink.Height; y++)
        {
            for (int x = 0; x < ink.Width; x++)
            {
                if (ids.Contains(labels[y * ink.Width + x]))
                {
                    xs.Add(x);
                    ys.Add(y);
                }
            }
        }

        if (xs.Count < 20)
        {
            return 0;
        }

        double Area(double deg)
        {
            double th = deg * Math.PI / 180;
            double cos = Math.Cos(th);
            double sin = Math.Sin(th);
            double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
            for (int i = 0; i < xs.Count; i++)
            {
                double u = xs[i] * cos + ys[i] * sin;
                double v = -xs[i] * sin + ys[i] * cos;
                uMin = Math.Min(uMin, u);
                uMax = Math.Max(uMax, u);
                vMin = Math.Min(vMin, v);
                vMax = Math.Max(vMax, v);
            }

            return (uMax - uMin + 1) * (vMax - vMin + 1);
        }

        double best = 0;
        double bestArea = Area(0);
        for (double d = -15; d <= 15.001; d += 0.5)
        {
            double a = Area(d);
            if (a < bestArea - 1e-9)
            {
                bestArea = a;
                best = d;
            }
        }

        double coarse = best;
        for (double d = coarse - 0.5; d <= coarse + 0.501; d += 0.1)
        {
            double a = Area(d);
            if (a < bestArea - 1e-9)
            {
                bestArea = a;
                best = d;
            }
        }

        return best;
    }

    /// <summary>
    /// 已并入符号的连通域像素在 theta 方向上的定向外接框（图像坐标，顺时针从左上起）：
    /// Grid 为网格四角（末端 +1 像素，与轴对齐约定一致），Pixels 为首末像素中心。
    /// </summary>
    private static ((double X, double Y)[] Grid, (double X, double Y)[] Pixels)? OrientedBox(BinaryMask ink, int[] labels, HashSet<Blob> used, ImageRect area, double thetaDeg)
    {
        var ids = new HashSet<int>(used.Select(b => b.Label));
        double th = thetaDeg * Math.PI / 180;
        double cos = Math.Cos(th);
        double sin = Math.Sin(th);
        double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
        int count = 0;
        for (int y = 0; y < ink.Height; y++)
        {
            for (int x = 0; x < ink.Width; x++)
            {
                if (!ids.Contains(labels[y * ink.Width + x]))
                {
                    continue;
                }

                count++;
                double u = x * cos + y * sin;
                double v = -x * sin + y * cos;
                uMin = Math.Min(uMin, u);
                uMax = Math.Max(uMax, u);
                vMin = Math.Min(vMin, v);
                vMax = Math.Max(vMax, v);
            }
        }

        if (count < 20)
        {
            return null;
        }

        (double X, double Y) Back(double u, double v)
        {
            return (area.X + u * cos - v * sin, area.Y + u * sin + v * cos);
        }

        return (
            new[] { Back(uMin, vMin), Back(uMax + 1, vMin), Back(uMax + 1, vMax + 1), Back(uMin, vMax + 1) },
            new[] { Back(uMin, vMin), Back(uMax, vMin), Back(uMax, vMax), Back(uMin, vMax) });
    }

    /// <summary>沿时钟边取灰度剖面，按自相关主周期返回模块数（偶数）；周期不明显时返回 0。</summary>
    private int PeriodCount(bool horizontal, double depth, double length, double threshold)
    {
        int n = Math.Max(40, (int)(length * 4));
        var prof = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sPos = (i + 0.5) / n;
            (double x, double y) = horizontal ? Map(sPos, depth) : Map(1 - depth, sPos);
            prof[i] = _image.Sample(x, y);
        }

        double mean = prof.Average();
        double var0 = prof.Sum(v => (v - mean) * (v - mean));
        if (var0 < 1e-6)
        {
            return 0;
        }

        // 周期 = 2 个模块；模块数 8–144 → 周期在 n/72 .. n/4 采样之间。
        int minLag = Math.Max(2, n / 72);
        int maxLag = n / 4;
        double best = 0;
        int bestLag = 0;
        double prevAc = 1;
        bool descending = true;
        for (int lag = 1; lag <= maxLag; lag++)
        {
            double acc = 0;
            for (int i = 0; i + lag < n; i++)
            {
                acc += (prof[i] - mean) * (prof[i + lag] - mean);
            }

            double ac = acc / var0 * n / (n - lag);
            // 取第一个从下降转为上升之后的最高峰（主周期），避免取到倍周期。
            if (descending && ac > prevAc)
            {
                descending = false;
            }

            if (!descending && lag >= minLag && ac > best)
            {
                best = ac;
                bestLag = lag;
            }

            if (!descending && bestLag > 0 && ac < best - 0.3)
            {
                break;
            }

            prevAc = ac;
        }

        if (bestLag == 0 || best < 0.5)
        {
            return 0;
        }

        double period = bestLag;
        int count = (int)Math.Round(2 * n / period);
        return count % 2 == 0 ? count : count + (2 * n / period > count ? 1 : -1);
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

        // 时钟边是严格的“黑白交替”：用剖面自相关的周期（= 2 个模块）估模块数，比数游程抗噪、抗亚像素边缘抖动
        // （3px 模块时游程计数会多出 1–2 个）。周期峰足够明显时用它。
        int byPeriod = PeriodCount(horizontal, depth, length, threshold);
        if (byPeriod > 0)
        {
            return byPeriod;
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
