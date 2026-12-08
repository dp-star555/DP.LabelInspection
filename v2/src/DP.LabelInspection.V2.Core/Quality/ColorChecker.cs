using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>颜色区测量哪些像素。</summary>
public enum EColorTarget
{
    /// <summary>只测油墨（与纸面明显不同的像素）：彩色文字、Logo、色条。</summary>
    Ink = 0,

    /// <summary>整个区域：色块、彩色底纹。</summary>
    Whole = 1,
}

/// <summary>颜色区的参考颜色与容差（随配方保存）。</summary>
public sealed class ColorCheckOptions
{
    /// <summary>是否已采集参考颜色。</summary>
    public bool HasReference { get; set; }

    public double ReferenceL { get; set; }

    public double ReferenceA { get; set; }

    public double ReferenceB { get; set; }

    /// <summary>采集时目标像素占区域的比例（0 = 不检查面积）。</summary>
    public double ReferenceCoverage { get; set; }

    /// <summary>允许的 CIEDE2000 色差：超过判 NG。印刷行业常用 3–6（严格）到 8–10（一般）。</summary>
    public double MaxDeltaE { get; set; } = 8;

    /// <summary>目标面积低于参考的这个比例判“漏印 / 褪色”。</summary>
    public double MinCoverageRatio { get; set; } = 0.5;

    public EColorTarget Target { get; set; } = EColorTarget.Ink;

    /// <summary>以纸面白为基准做白平衡：抵消光源色温与曝光变化（默认开；整张标签都是彩色底时关掉）。</summary>
    public bool WhiteBalance { get; set; } = true;

    public LabColor Reference
    {
        get { return new LabColor(ReferenceL, ReferenceA, ReferenceB); }
    }

    public ColorCheckOptions Clone()
    {
        return (ColorCheckOptions)MemberwiseClone();
    }
}

/// <summary>一次颜色测量。</summary>
public sealed record ColorMeasurement(LabColor Color, double Coverage, int Pixels);

/// <summary>
/// 颜色检查：以纸面白为基准做白平衡（von Kries：各通道除以纸面白），再把目标像素换算到 Lab，取各分量中位数与参考比较 CIEDE2000。
/// 白平衡后，光源偏黄偏蓝、曝光高低只要整体一致都会被抵消，所以参考颜色可以在一个现场采集、在另一个现场使用。
/// </summary>
public sealed class ColorChecker
{
    /// <summary>与纸面的色差（CIE76）超过它的像素算油墨。</summary>
    public const double InkThreshold = 18;

    private readonly GradingProfile _p;

    public ColorChecker(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>
    /// 纸面白：纸面（找不到纸面时整图）内亮度最高的 10% 像素各通道的中位数。
    /// 返回 null 表示太暗（纸面白低于 40），无法做白平衡。
    /// </summary>
    public static (double R, double G, double B)? PaperWhite(ColorImage image, ImageRect? paper)
    {
        ImageRect r = (paper ?? image.Bounds).ClampTo(image.Width, image.Height);
        int step = Math.Max(1, (int)Math.Sqrt((double)r.Width * r.Height / 200000));
        var lum = new List<(int L, int I)>();
        for (int y = r.Y; y < r.Bottom; y += step)
        {
            for (int x = r.X; x < r.Right; x += step)
            {
                int i = (y * image.Width + x) * 3;
                lum.Add((image.Pixels[i] * 299 + image.Pixels[i + 1] * 587 + image.Pixels[i + 2] * 114, i));
            }
        }

        if (lum.Count < 16)
        {
            return null;
        }

        lum.Sort((a, b) => b.L.CompareTo(a.L));
        int n = Math.Max(8, lum.Count / 10);
        // 去掉最亮的 1%（高光反射），取其后的 10%。
        int skip = lum.Count / 100;
        var top = lum.Skip(skip).Take(n).ToList();
        double Med(int c)
        {
            var v = top.Select(t => (double)image.Pixels[t.I + c]).ToArray();
            return ImageOps.Median(v);
        }

        (double R, double G, double B) w = (Med(0), Med(1), Med(2));
        return Math.Max(w.R, Math.Max(w.G, w.B)) < 40 ? null : w;
    }

    /// <summary>测量区域颜色。<paramref name="white"/> 为空表示不做白平衡。</summary>
    public static ColorMeasurement? Measure(ColorImage image, ImageRect rect, (double R, double G, double B)? white, EColorTarget target)
    {
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        if (r.Width < 2 || r.Height < 2)
        {
            return null;
        }

        double kr = white is { } w1 ? 255 / Math.Max(1, w1.R) : 1;
        double kg = white is { } w2 ? 255 / Math.Max(1, w2.G) : 1;
        double kb = white is { } w3 ? 255 / Math.Max(1, w3.B) : 1;
        LabColor paper = white != null ? ColorScience.ToLab(255, 255, 255) : PaperOfZone(image, r);
        int step = Math.Max(1, (int)Math.Sqrt((double)r.Width * r.Height / 60000));
        var ls = new List<double>();
        var a = new List<double>();
        var b = new List<double>();
        int total = 0;
        for (int y = r.Y; y < r.Bottom; y += step)
        {
            for (int x = r.X; x < r.Right; x += step)
            {
                int i = (y * image.Width + x) * 3;
                LabColor lab = ColorScience.ToLab(image.Pixels[i] * kr, image.Pixels[i + 1] * kg, image.Pixels[i + 2] * kb);
                total++;
                if (target == EColorTarget.Ink && ColorScience.DeltaE76(lab, paper) < InkThreshold)
                {
                    continue;
                }

                ls.Add(lab.L);
                a.Add(lab.A);
                b.Add(lab.B);
            }
        }

        if (total == 0)
        {
            return null;
        }

        double coverage = (double)ls.Count / total;
        if (ls.Count == 0)
        {
            return new ColorMeasurement(paper, 0, 0);
        }

        var color = new LabColor(ImageOps.Median(ls.ToArray()), ImageOps.Median(a.ToArray()), ImageOps.Median(b.ToArray()));
        return new ColorMeasurement(color, coverage, ls.Count);
    }

    /// <summary>不做白平衡时，用区域内最亮的 10% 当作纸面。</summary>
    private static LabColor PaperOfZone(ColorImage image, ImageRect r)
    {
        (double R, double G, double B) w = PaperWhite(image, r) ?? (255, 255, 255);
        return ColorScience.ToLab(w.R, w.G, w.B);
    }

    /// <summary>检测一个颜色区：色差评级 + 面积检查。</summary>
    public QualityResult Grade(ColorImage? image, ImageRect rect, ColorCheckOptions o, (double R, double G, double B)? white, List<Finding> findings)
    {
        var res = new QualityResult { Method = "颜色（CIEDE2000，纸面白平衡）" };
        if (image == null)
        {
            findings.Add(new Finding("color_image_missing", EVerdict.Error, "颜色区需要彩色图像：相机为黑白或宿主只传了灰度图", rect));
            res.Metrics.Add(new QualityMetric("delta_e", "色差 ΔE00", 0, 0, "", applicable: false) { Note = "无彩色图像" });
            return res;
        }

        if (!o.HasReference)
        {
            findings.Add(new Finding("color_reference_missing", EVerdict.Error, "颜色区还没有采集参考颜色", rect));
            res.Metrics.Add(new QualityMetric("delta_e", "色差 ΔE00", 0, 0, "", applicable: false) { Note = "未采集参考" });
            return res;
        }

        if (o.WhiteBalance && white == null)
        {
            findings.Add(new Finding("color_white_unknown", EVerdict.Review, "图像太暗，找不到纸面白，颜色未做白平衡", rect));
        }

        ColorMeasurement? m = Measure(image, rect, o.WhiteBalance ? white : null, o.Target);
        if (m == null)
        {
            findings.Add(new Finding("color_measure_failed", EVerdict.Error, "颜色区超出图像或过小", rect));
            return res;
        }

        double maxDe = Math.Max(0.5, o.MaxDeltaE);
        var t = new GradeThresholds(maxDe * 0.5, maxDe * 0.75, maxDe, maxDe * 1.5, false);
        if (o.ReferenceCoverage > 0)
        {
            double ratio = m.Coverage / o.ReferenceCoverage;
            res.Metrics.Add(new QualityMetric("color_coverage", "颜色面积/参考", Math.Round(ratio, 2), ratio >= o.MinCoverageRatio ? 4 : 0) { Informational = true });
            if (ratio < o.MinCoverageRatio)
            {
                findings.Add(new Finding("color_missing", EVerdict.Fail, $"颜色面积只有参考的 {ratio:P0}（漏印、褪色或色带用错）", rect));
            }
        }

        if (m.Pixels == 0)
        {
            if (!findings.Any(f => f.Code == "color_missing"))
            {
                findings.Add(new Finding("color_missing", EVerdict.Fail, "区域内没有与纸面不同的颜色（漏印）", rect));
            }

            res.Metrics.Add(new QualityMetric("delta_e", "色差 ΔE00", 0, 0) { Note = "无油墨" });
            res.Grade = 0;
            return res;
        }

        double de = ColorScience.DeltaE2000(o.Reference, m.Color);
        var metric = new QualityMetric("delta_e", "色差 ΔE00", Math.Round(de, 1), t.Continuous(de))
        {
            Note = $"实测 {m.Color} / 参考 {o.Reference}",
        };
        res.AddAndRecompute(metric);
        res.Metrics.Add(new QualityMetric("lab_l", "明度 L*", Math.Round(m.Color.L, 1), 4) { Informational = true });
        res.Metrics.Add(new QualityMetric("lab_chroma", "彩度 C*", Math.Round(m.Color.Chroma, 1), 4) { Informational = true });
        if (de > maxDe)
        {
            string hint = Describe(o.Reference, m.Color);
            findings.Add(new Finding("color_mismatch", EVerdict.Fail, $"颜色偏差 ΔE00 {de:F1} > 允许 {maxDe:F1}{hint}", rect));
        }

        return res;
    }

    /// <summary>用通俗的话说明偏在哪里：明度（偏深/偏浅）、彩度（发灰/偏艳）、色相（偏向哪种颜色）。</summary>
    private static string Describe(LabColor reference, LabColor actual)
    {
        var parts = new List<string>();
        double dl = actual.L - reference.L;
        if (Math.Abs(dl) >= 5)
        {
            parts.Add(dl > 0 ? "偏浅" : "偏深");
        }

        double dc = actual.Chroma - reference.Chroma;
        if (Math.Abs(dc) >= Math.Max(5, reference.Chroma * 0.2))
        {
            parts.Add(dc < 0 ? "发灰 / 变淡" : "偏艳");
        }

        if (reference.Chroma > 10 && actual.Chroma > 10)
        {
            double h1 = Math.Atan2(reference.B, reference.A) * 180 / Math.PI;
            double h2 = Math.Atan2(actual.B, actual.A) * 180 / Math.PI;
            double dh = h2 - h1;
            dh = dh > 180 ? dh - 360 : dh < -180 ? dh + 360 : dh;
            if (Math.Abs(dh) >= 12)
            {
                parts.Add("色相偏向" + HueName(h2));
            }
        }

        return parts.Count == 0 ? "" : "（" + string.Join("、", parts) + "）";
    }

    private static string HueName(double hueDeg)
    {
        double h = hueDeg < 0 ? hueDeg + 360 : hueDeg;
        return h switch
        {
            < 20 => "品红",
            < 55 => "红",
            < 75 => "橙",
            < 105 => "黄",
            < 165 => "黄绿",
            < 215 => "绿",
            < 255 => "青",
            < 300 => "蓝",
            < 340 => "紫",
            _ => "品红",
        };
    }
}
