using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 二维码打印质量评分（ISO/IEC 15415 近似）。
/// QR：由三个寻像图形中心建立模块网格（按时序图形校验确定版本尺寸），逐模块采样后计算
/// 符号反差、调制比、固定图形损伤、轴向不均匀、网格不均匀（有校正图形时）、静区、印刷增益。
/// 未使用纠错量（UEC）需要解码器内部数据，标为不可测量，不参与综合等级。
/// 其他二维码或网格建立失败时退化为“反差 + 译码”评分并在报告中注明。
/// </summary>
public sealed class MatrixCodeGrader
{
    private readonly GradingProfile _p;

    public MatrixCodeGrader(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>
    /// 版面上其他对象（其他区域）的位置。静区里落在这些对象上的模块属于版面设计（例如紧贴二维码的人读文字），
    /// 不算印刷缺陷，不计入静区暗模块，只在备注中说明。
    /// </summary>
    public IReadOnlyList<ImageRect> LayoutObstacles { get; set; } = Array.Empty<ImageRect>();

    public QualityResult Grade(GrayImage image, ImageRect symbolRect, BarcodeReading? reading, bool decoded, bool checkQuietZone, List<Finding> findings, bool expectDataMatrix = false)
    {
        return LowResolution(Perspective(GradeCore(image, symbolRect, reading, decoded, checkQuietZone, findings, expectDataMatrix), symbolRect, findings));
    }

    /// <summary>对边/寻像图形大小相对差超过此值视为透视（成像问题）。打印只产生平行四边形，测量噪声约 1–2%。</summary>
    internal const double PerspectiveLimit = 0.04;

    /// <summary>
    /// 码有明显透视（相机没正对、标签不平）时，轴向/网格不均匀度含拍摄角度成分，不能归咎于打印：
    /// 改为仅供参考并给出复核提示（与“成像问题报复核、不报打印 NG”的原则一致）。模块采样已按透视校正，其余指标照常评级。
    /// </summary>
    private static QualityResult Perspective(QualityResult r, ImageRect rect, List<Finding> findings)
    {
        QualityMetric? p = r.Metrics.FirstOrDefault(m => m.Key == "perspective");
        if (p == null || p.Value / 100 <= PerspectiveLimit)
        {
            return r;
        }

        foreach (QualityMetric m in r.Metrics.Where(m => m.Key is "axial_nonuniformity" or "grid_nonuniformity" && m.Applicable && !m.Informational))
        {
            m.Informational = true;
            m.Note = $"码有透视（{p.Value:F0}%），含拍摄角度成分，仅供参考";
        }

        QualityMetric? worst = r.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).FirstOrDefault();
        if (worst != null)
        {
            r.Grade = worst.Grade;
            r.LimitingMetric = worst.Key;
        }

        r.Method += $"（透视 {p.Value:F0}%：轴向/网格不均匀度不参与评级）";
        findings.Add(new Finding("code_perspective", EVerdict.Review,
            $"码的对边/寻像图形大小相差 {p.Value:F0}%，相机没有正对标签或标签不平：已按透视校正采样，轴向/网格不均匀度不参与评级。建议调整相机角度或开启透视矫正", rect));
        return r;
    }

    /// <summary>
    /// 模块小于 <see cref="GradingThresholds.MinModulePixels"/> 像素时，调制比和网格不均匀度主要反映相机分辨率/对焦
    /// 而不是印刷（与一维码同一规则）：改为仅供参考，不参与评级；反差、译码、固定图形、轴向不均匀照常评级。
    /// </summary>
    private QualityResult LowResolution(QualityResult r)
    {
        QualityMetric? x = r.Metrics.FirstOrDefault(m => m.Key == "x_dimension");
        if (x == null || x.Value <= 0 || x.Value >= _p.MinModulePixels)
        {
            return r;
        }

        bool changed = false;
        foreach (QualityMetric m in r.Metrics.Where(m => m.Key is "modulation" or "grid_nonuniformity" && !m.Informational))
        {
            m.Informational = true;
            m.Note = $"模块 {x.Value:F1}px < {_p.MinModulePixels:F0}px，受相机分辨率限制，仅供参考";
            changed = true;
        }

        if (!changed)
        {
            return r;
        }

        QualityMetric? worst = r.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).FirstOrDefault();
        if (worst != null)
        {
            r.Grade = worst.Grade;
            r.LimitingMetric = worst.Key;
        }

        r.Method += $"（分辨率不足：X={x.Value:F1}px，调制比/网格不均匀度不参与评级）";
        return r;
    }

    private QualityResult GradeCore(GrayImage image, ImageRect symbolRect, BarcodeReading? reading, bool decoded, bool checkQuietZone, List<Finding> findings, bool expectDataMatrix)
    {
        double decodeGrade = decoded ? 4 : 0;
        if (!decoded)
        {
            findings.Add(new Finding("code_not_decoded", EVerdict.Fail, "二维码无法译码，质量等级为 F", symbolRect));
        }

        if (reading != null && reading.Symbology == EBarcodeSymbology.QrCode && reading.Points.Count >= 3)
        {
            QualityResult? qr = GradeQr(image, reading, decodeGrade, checkQuietZone, findings);
            if (qr != null)
            {
                return qr;
            }
        }

        bool dm = reading?.Symbology == EBarcodeSymbology.DataMatrix || (reading == null && expectDataMatrix);
        if (dm)
        {
            ImageRect search = reading != null ? reading.Bounds.Inflate(4, 4).Intersect(symbolRect.Inflate(8, 8)) : symbolRect;
            if (search.IsEmpty)
            {
                search = symbolRect;
            }

            QualityResult? r = GradeDataMatrix(image, search, decodeGrade, checkQuietZone, findings);
            if (r != null)
            {
                return r;
            }
        }

        return GradeGeneric(image, reading?.Bounds ?? symbolRect, decodeGrade);
    }

    private QualityResult? GradeDataMatrix(GrayImage image, ImageRect search, double decodeGrade, bool checkQz, List<Finding> findings)
    {
        DataMatrixGrid? g = DataMatrixGrid.TryBuild(image, search, out _);
        if (g == null)
        {
            return null;
        }

        int cols = g.Cols;
        int rows = g.Rows;
        var gray = new double[cols, rows];
        var all = new List<double>(cols * rows);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                gray[c, r] = g.SampleGray(c, r);
                all.Add(_p.Reflectance(gray[c, r]));
            }
        }

        all.Sort();
        int tail = Math.Max(1, all.Count / 10);
        double rmin = all.Take(tail).Average();
        double rmax = all.Skip(all.Count - tail).Average();
        double sc = rmax - rmin;
        double gt = (rmax + rmin) / 2;
        var res = new QualityResult { Method = "ISO/IEC 15415 近似（DataMatrix 模块网格）" };
        res.Metrics.Add(new QualityMetric("decode", "译码", decodeGrade / 4, decodeGrade));
        res.Metrics.Add(new QualityMetric("symbol_contrast", "符号反差 SC", Math.Round(sc, 1), _p.SymbolContrast.Discrete(sc), "%"));

        // ECC200 纠错约占码字的 25%–60%，此处保守按 7% 作为允许劣化模块比例。
        var mods = new List<double>(cols * rows);
        foreach (double v in all)
        {
            mods.Add(sc <= 0 ? 0 : 2 * Math.Abs(v - gt) / sc);
        }

        mods.Sort();
        double modValue = mods[Math.Min(mods.Count - 1, (int)Math.Floor(0.07 * mods.Count))];
        res.Metrics.Add(new QualityMetric("modulation", "调制比 MOD", Math.Round(modValue, 3), _p.MatrixModulation.Discrete(modValue)) { Note = "允许 7% 模块劣化" });

        bool Dark(int c, int r)
        {
            return _p.Reflectance(gray[c, r]) < gt;
        }

        int lErrors = 0;
        int clockErrors = 0;
        for (int r = 0; r < rows; r++)
        {
            lErrors += Dark(0, r) ? 0 : 1;
            clockErrors += Dark(cols - 1, r) == (r % 2 == 1) ? 0 : 1;
        }

        for (int c = 0; c < cols; c++)
        {
            lErrors += Dark(c, rows - 1) ? 0 : 1;
            clockErrors += Dark(c, 0) == (c % 2 == 0) ? 0 : 1;
        }

        int fpd = Math.Max(lErrors, clockErrors);
        double fpdGrade = fpd == 0 ? 4 : fpd == 1 ? 3 : fpd == 2 ? 2 : fpd <= 4 ? 1 : 0;
        res.Metrics.Add(new QualityMetric("fixed_pattern_damage", "固定图形损伤", fpd, fpdGrade, "模块") { Note = $"L 边 {lErrors}，时钟边 {clockErrors}" });

        double mw = g.ModuleWidth;
        double mh = g.ModuleHeight;
        double an = Math.Abs(mw - mh) / ((mw + mh) / 2);
        res.Metrics.Add(new QualityMetric("axial_nonuniformity", "轴向不均匀 AN", Math.Round(an, 3), _p.AxialNonUniformity.Discrete(an)));

        double thresholdGray = 0;
        {
            double lo = double.MaxValue;
            double hi = double.MinValue;
            foreach (double v in gray)
            {
                lo = Math.Min(lo, v);
                hi = Math.Max(hi, v);
            }

            thresholdGray = (lo + hi) / 2;
        }

        double gn = g.ClockEdgeDeviation(thresholdGray);
        res.Metrics.Add(new QualityMetric("grid_nonuniformity", "网格不均匀 GN", Math.Round(gn, 3), _p.GridNonUniformity.Discrete(gn), "模块") { Note = "时钟边实际边缘与理想网格的最大偏差" });
        res.Metrics.Add(new QualityMetric("unused_ec", "未使用纠错 UEC", 0, 0, "", applicable: false) { Note = "需解码器内部数据，已以调制比容差近似" });

        if (checkQz)
        {
            int dark = 0;
            int layout = 0;
            bool measurable = true;
            for (int r = -1; r <= rows && measurable; r++)
            {
                for (int c = -1; c <= cols; c++)
                {
                    if (c >= 0 && c < cols && r >= 0 && r < rows)
                    {
                        continue;
                    }

                    (double x, double y) = g.ModuleCenter(c, r);
                    if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
                    {
                        measurable = false;
                        break;
                    }

                    if (InObstacle(x, y))
                    {
                        layout++;
                        continue;
                    }

                    if (_p.Reflectance(g.SampleGray(c, r)) < gt)
                    {
                        dark++;
                    }
                }
            }

            if (measurable)
            {
                double qzGrade = dark == 0 ? 4 : dark <= 2 ? 2 : 0;
                res.Metrics.Add(new QualityMetric("quiet_zone", "静区(1模块)", dark, qzGrade, "暗模块") { Note = LayoutNote(layout) });
                if (qzGrade == 0)
                {
                    findings.Add(new Finding("code_quiet_zone", EVerdict.Fail, $"DataMatrix 静区内有 {dark} 个暗模块", g.Bounds));
                }
            }
            else
            {
                res.Metrics.Add(new QualityMetric("quiet_zone", "静区", 0, 0, "", applicable: false) { Note = "码贴近图像边缘" });
            }
        }

        res.Metrics.Add(new QualityMetric("perspective", "透视（对边长度差）", Math.Round(g.Perspective * 100, 1), 4, "%") { Informational = true });
        res.Metrics.Add(new QualityMetric("grid_size", "模块数(列)", cols, 4, $"列 × {rows} 行") { Informational = true });
        res.Metrics.Add(new QualityMetric("x_dimension", "模块尺寸", Math.Round((mw + mh) / 2, 2), 4, "px") { Informational = true });
        QualityMetric worst = res.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).First();
        res.Grade = worst.Grade;
        res.LimitingMetric = worst.Key;
        return res;
    }

    private QualityResult GradeGeneric(GrayImage image, ImageRect rect, double decodeGrade)
    {
        var r = new QualityResult { Method = "ISO/IEC 15415 简化（未建立模块网格，仅反差+译码）" };
        ImageRect z = rect.ClampTo(image.Width, image.Height);
        if (z.IsEmpty)
        {
            r.Metrics.Add(new QualityMetric("decode", "译码", decodeGrade / 4, decodeGrade));
            return r;
        }

        int[] hist = Thresholding.Histogram(image, z);
        (double rmax, double rmin) = TailMeans(hist);
        double sc = _p.Reflectance(rmax) - _p.Reflectance(rmin);
        double scGrade = _p.SymbolContrast.Discrete(sc);
        r.Metrics.Add(new QualityMetric("decode", "译码", decodeGrade / 4, decodeGrade));
        r.Metrics.Add(new QualityMetric("symbol_contrast", "符号反差 SC", Math.Round(sc, 1), scGrade, "%"));
        r.Metrics.Add(new QualityMetric("modulation", "调制比", 0, 0, "", applicable: false) { Note = "未建立模块网格" });
        r.Metrics.Add(new QualityMetric("unused_ec", "未使用纠错", 0, 0, "", applicable: false) { Note = "需解码器内部数据" });
        r.Grade = Math.Min(decodeGrade, scGrade);
        r.LimitingMetric = decodeGrade <= scGrade ? "decode" : "symbol_contrast";
        return r;
    }

    private static (double hi, double lo) TailMeans(int[] hist)
    {
        long total = hist.Sum(h => (long)h);
        long tail = Math.Max(1, total / 10);
        double lo = 0;
        long n = 0;
        for (int i = 0; i < 256 && n < tail; i++)
        {
            long take = Math.Min(hist[i], tail - n);
            lo += take * i;
            n += take;
        }

        lo /= Math.Max(1, n);
        double hi = 0;
        n = 0;
        for (int i = 255; i >= 0 && n < tail; i--)
        {
            long take = Math.Min(hist[i], tail - n);
            hi += take * i;
            n += take;
        }

        hi /= Math.Max(1, n);
        return (hi, lo);
    }

    private QualityResult? GradeQr(GrayImage image, BarcodeReading reading, double decodeGrade, bool checkQz, List<Finding> findings)
    {
        (double X, double Y) tl = reading.Points[0];
        (double X, double Y) tr = reading.Points[1];
        (double X, double Y) bl = reading.Points[2];
        double dTop = Dist(tl, tr);
        double dLeft = Dist(tl, bl);
        double avg = (dTop + dLeft) / 2;

        int bestD = 0;
        double bestScore = 0;
        for (int d = 21; d <= 177; d += 4)
        {
            double m = avg / (d - 7);
            if (m < 1.2)
            {
                break;
            }

            var grid = new QrGrid(image, tl, tr, bl, d, _p, Align(reading));
            double score = grid.TimingScore();
            if (score > bestScore + 1e-9)
            {
                bestScore = score;
                bestD = d;
            }
        }

        if (bestD == 0 || bestScore < 0.75)
        {
            return null;
        }

        var g = new QrGrid(image, tl, tr, bl, bestD, _p, Align(reading));
        int dim = bestD;
        var samples = new double[dim, dim];
        var all = new List<double>(dim * dim);
        for (int r = 0; r < dim; r++)
        {
            for (int c = 0; c < dim; c++)
            {
                samples[c, r] = g.SampleModule(c, r);
                all.Add(samples[c, r]);
            }
        }

        all.Sort();
        int tail = Math.Max(1, all.Count / 10);
        double rmin = all.Take(tail).Average();
        double rmax = all.Skip(all.Count - tail).Average();
        double sc = rmax - rmin;
        double gt = (rmax + rmin) / 2;
        var res = new QualityResult { Method = "ISO/IEC 15415 近似（QR 模块网格）" };
        res.Metrics.Add(new QualityMetric("decode", "译码", decodeGrade / 4, decodeGrade));
        double scGrade = _p.SymbolContrast.Discrete(sc);
        res.Metrics.Add(new QualityMetric("symbol_contrast", "符号反差 SC", Math.Round(sc, 1), scGrade, "%"));

        // 调制比：逐模块 2|R-GT|/SC，按纠错能力的一半作为允许劣化比例（UEC 近似）。
        double tolerance = EcTolerance(reading);
        var mods = new List<double>(dim * dim);
        for (int r = 0; r < dim; r++)
        {
            for (int c = 0; c < dim; c++)
            {
                mods.Add(sc <= 0 ? 0 : 2 * Math.Abs(samples[c, r] - gt) / sc);
            }
        }

        mods.Sort();
        double modValue = mods[Math.Min(mods.Count - 1, (int)Math.Floor(tolerance * mods.Count))];
        double modGrade = _p.MatrixModulation.Discrete(modValue);
        res.Metrics.Add(new QualityMetric("modulation", "调制比 MOD", Math.Round(modValue, 3), modGrade) { Note = $"允许 {tolerance:P0} 模块劣化" });

        // 固定图形损伤：三个寻像图形 + 分隔符 + 时序图形。
        int worstFinder = 0;
        foreach ((int ox, int oy) in new[] { (0, 0), (dim - 7, 0), (0, dim - 7) })
        {
            int errors = 0;
            for (int dy = -1; dy <= 7; dy++)
            {
                for (int dx = -1; dx <= 7; dx++)
                {
                    int c = ox + dx;
                    int r = oy + dy;
                    if (c < 0 || r < 0 || c >= dim || r >= dim)
                    {
                        continue;
                    }

                    bool expectedDark = FinderDark(dx, dy);
                    bool dark = samples[c, r] < gt;
                    if (dark != expectedDark)
                    {
                        errors++;
                    }
                }
            }

            worstFinder = Math.Max(worstFinder, errors);
        }

        int timingErrors = 0;
        for (int i = 8; i < dim - 8; i++)
        {
            bool expectedDark = i % 2 == 0;
            if ((samples[i, 6] < gt) != expectedDark)
            {
                timingErrors++;
            }

            if ((samples[6, i] < gt) != expectedDark)
            {
                timingErrors++;
            }
        }

        int fpdErrors = Math.Max(worstFinder, timingErrors);
        double fpdGrade = fpdErrors == 0 ? 4 : fpdErrors == 1 ? 3 : fpdErrors == 2 ? 2 : fpdErrors <= 4 ? 1 : 0;
        res.Metrics.Add(new QualityMetric("fixed_pattern_damage", "固定图形损伤", fpdErrors, fpdGrade, "模块") { Note = $"寻像最差 {worstFinder}，时序 {timingErrors}" });

        double an = Math.Abs(dTop - dLeft) / avg;
        double anGrade = _p.AxialNonUniformity.Discrete(an);
        res.Metrics.Add(new QualityMetric("axial_nonuniformity", "轴向不均匀 AN", Math.Round(an, 3), anGrade));

        if (reading.Points.Count >= 4 && dim >= 25)
        {
            // 理想（仿射）网格预测的校正图形位置与实测的偏差；采样网格本身已用单应，这里必须用仿射网格。
            var affine = new QrGrid(image, tl, tr, bl, dim, _p);
            (double X, double Y) predicted = affine.ModuleCenter(dim - 7, dim - 7);
            double dev = Dist(predicted, reading.Points[3]) / affine.ModuleSize;
            double gnGrade = _p.GridNonUniformity.Discrete(dev);
            res.Metrics.Add(new QualityMetric("grid_nonuniformity", "网格不均匀 GN", Math.Round(dev, 3), gnGrade, "模块"));
        }
        else
        {
            res.Metrics.Add(new QualityMetric("grid_nonuniformity", "网格不均匀 GN", 0, 0, "", applicable: false) { Note = "无校正图形（版本1）" });
        }

        res.Metrics.Add(new QualityMetric("unused_ec", "未使用纠错 UEC", 0, 0, "", applicable: false) { Note = "需解码器内部数据，已以调制比容差近似" });

        if (checkQz)
        {
            int dark = 0;
            int layout = 0;
            bool measurable = true;
            for (int r = -4; r < dim + 4 && measurable; r++)
            {
                for (int c = -4; c < dim + 4; c++)
                {
                    if (c >= 0 && c < dim && r >= 0 && r < dim)
                    {
                        continue;
                    }

                    (double x, double y) = g.ModuleCenter(c, r);
                    if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
                    {
                        measurable = false;
                        break;
                    }

                    if (InObstacle(x, y))
                    {
                        layout++;
                        continue;
                    }

                    if (g.SampleModule(c, r) < gt)
                    {
                        dark++;
                    }
                }
            }

            if (measurable)
            {
                double qzGrade = dark == 0 ? 4 : dark <= 2 ? 2 : 0;
                res.Metrics.Add(new QualityMetric("quiet_zone", "静区(4模块)", dark, qzGrade, "暗模块") { Note = LayoutNote(layout) });
                if (qzGrade == 0)
                {
                    findings.Add(new Finding("code_quiet_zone", EVerdict.Fail, $"二维码静区内有 {dark} 个暗模块", reading.Bounds));
                }
            }
            else
            {
                res.Metrics.Add(new QualityMetric("quiet_zone", "静区", 0, 0, "", applicable: false) { Note = "码贴近图像边缘" });
            }
        }

        // 印刷增益：暗像素比例 - 暗模块比例（正值 = 墨迹扩散）。
        int darkModules = 0;
        for (int r = 0; r < dim; r++)
        {
            for (int c = 0; c < dim; c++)
            {
                if (samples[c, r] < gt)
                {
                    darkModules++;
                }
            }
        }

        res.Metrics.Add(new QualityMetric("print_growth", "印刷增益", Math.Round(g.InkPixelFraction(gt) - (double)darkModules / (dim * dim), 3), 4) { Informational = true });
        (double Width, double Height)[]? finders = g.FinderSizes(GrayMid(image, g, dim));
        if (finders != null)
        {
            double Spread(IEnumerable<double> v)
            {
                double[] a = v.ToArray();
                return (a.Max() - a.Min()) / a.Average();
            }

            double spread = Math.Max(Spread(finders.Select(f => f.Width)), Spread(finders.Select(f => f.Height)));
            res.Metrics.Add(new QualityMetric("perspective", "透视（寻像图形大小差）", Math.Round(spread * 100, 1), 4, "%") { Informational = true });
        }

        res.Metrics.Add(new QualityMetric("grid_size", "模块数", dim, 4, $"({(dim - 17) / 4}版)") { Informational = true });
        res.Metrics.Add(new QualityMetric("x_dimension", "模块尺寸", Math.Round(g.ModuleSize, 2), 4, "px") { Informational = true });

        List<QualityMetric> graded = res.Metrics.Where(m => m.Applicable && !m.Informational).ToList();
        QualityMetric worst = graded.OrderBy(m => m.Grade).First();
        res.Grade = worst.Grade;
        res.LimitingMetric = worst.Key;
        return res;
    }

    /// <summary>右下校正图形中心（ZXing 对版本 ≥2 的 QR 给出第 4 个定位点）。</summary>
    private static (double X, double Y)? Align(BarcodeReading reading)
    {
        return reading.Points.Count >= 4 ? reading.Points[3] : null;
    }

    /// <summary>模块中心灰度的暗/亮两端（各 10%）均值的中点。</summary>
    private static double GrayMid(GrayImage image, QrGrid g, int dim)
    {
        var v = new List<double>(dim * dim);
        for (int r = 0; r < dim; r++)
        {
            for (int c = 0; c < dim; c++)
            {
                (double x, double y) = g.ModuleCenter(c, r);
                v.Add(image.Sample(x, y));
            }
        }

        v.Sort();
        int tail = Math.Max(1, v.Count / 10);
        return (v.Take(tail).Average() + v.Skip(v.Count - tail).Average()) / 2;
    }

    private static double EcTolerance(BarcodeReading reading)
    {
        // 读码器可在 Text 之外提供纠错等级；缺省按 L 级(7%)的一半保守估计。
        return reading.ErrorCorrectionLevel switch
        {
            "H" => 0.15,
            "Q" => 0.12,
            "M" => 0.07,
            _ => 0.035,
        };
    }

    private static bool FinderDark(int dx, int dy)
    {
        if (dx < 0 || dy < 0 || dx > 6 || dy > 6)
        {
            return false;
        }

        if (dx == 0 || dx == 6 || dy == 0 || dy == 6)
        {
            return true;
        }

        if (dx == 1 || dx == 5 || dy == 1 || dy == 5)
        {
            return false;
        }

        return true;
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b)
    {
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }

    private bool InObstacle(double x, double y)
    {
        foreach (ImageRect o in LayoutObstacles)
        {
            if (o.Contains((int)x, (int)y))
            {
                return true;
            }
        }

        return false;
    }

    private static string? LayoutNote(int layout)
    {
        return layout > 0 ? $"{layout} 个静区模块被版面上的其他对象占用（设计如此，不计入）" : null;
    }
}
