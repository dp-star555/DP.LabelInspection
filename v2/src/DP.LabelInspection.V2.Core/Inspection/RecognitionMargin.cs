using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Inspection;

/// <summary>
/// 识别余量：已经读出的区域，沿三个方向分别逐级变差后重读，看各自还能撑几级。回答“这次读出来是稳稳的，还是刚好擦边，怕什么”。
/// <list type="bullet">
/// <item>反差：灰度向均值收缩（墨淡、色带浓度低、反光发白）。</item>
/// <item>模糊：高斯模糊，σ 以像素计（失焦、振动、分辨率不足）——窄条/小模块的码最怕它。</item>
/// <item>噪声：高斯噪声，σ 按本图纸墨灰度差的比例（增益高、暗光），与曝光无关。</item>
/// </list>
/// 同样是 A 级印刷，模块只有 2px 的码模糊余量可能只有 1 级；同样读得出，墨淡的码反差余量只有 2 级。
/// 总余量取三者最小。噪声确定性生成，结果可复现。
/// </summary>
public static class RecognitionMargin
{
    public const int MaxLevel = 4;

    /// <summary>三个方向的四级参数。</summary>
    public static IReadOnlyList<(string Key, string Name, double[] Steps)> Axes { get; } = new[]
    {
        ("contrast", "反差", new[] { 0.50, 0.30, 0.20, 0.12 }),
        ("blur", "模糊", new[] { 0.8, 1.2, 1.6, 2.0 }),
        ("noise", "噪声", new[] { 0.05, 0.10, 0.15, 0.20 }),
    };

    /// <summary>按某个方向的第 level 级变差（level 从 0 开始）。</summary>
    public static GrayImage Degrade(GrayImage src, string axis, int level)
    {
        double step = Axes.First(a => a.Key == axis).Steps[level];
        return axis switch
        {
            "contrast" => Contrast(src, step),
            "blur" => ImageOps.GaussianBlur(src, step),
            _ => Noise(src, step * Range(src), 7919 + level),
        };
    }

    /// <summary>逐个方向、逐级重读，每个方向遇到第一次读不出就停。</summary>
    public static MarginResult Probe(GrayImage crop, Func<GrayImage, bool> stillReads)
    {
        var levels = new Dictionary<string, int>();
        var notes = new List<string>();
        foreach ((string key, string name, double[] steps) in Axes)
        {
            int passed = 0;
            while (passed < steps.Length && stillReads(Degrade(crop, key, passed)))
            {
                passed++;
            }

            levels[key] = passed;
            notes.Add(passed == MaxLevel ? $"{name} {passed}/4" : $"{name} {passed}/4（{Step(key, steps[passed])}读不出）");
        }

        int min = levels.Values.Min();
        string weakest = string.Join("、", Axes.Where(a => levels[a.Key] == min).Select(a => a.Name));
        string summary = min == MaxLevel ? "三个方向都撑到最重一级" : $"最怕{weakest}";
        return new MarginResult(min, levels, $"{summary}：{string.Join("，", notes)}");
    }

    /// <summary>余量对应的等级字母。</summary>
    public static string Letter(int passed)
    {
        return passed switch
        {
            >= 4 => "A",
            3 => "B",
            2 => "C",
            1 => "D",
            _ => "F",
        };
    }

    private static string Step(string axis, double v)
    {
        return axis switch
        {
            "contrast" => $"反差降到 {v:P0} ",
            "blur" => $"模糊 σ{v:0.#}px ",
            _ => $"噪声 {v:P0} 纸墨差 ",
        };
    }

    private static GrayImage Contrast(GrayImage src, double k)
    {
        double mean = src.Pixels.Average(b => (double)b);
        GrayImage img = src.Clone();
        byte[] px = img.Pixels;
        for (int i = 0; i < px.Length; i++)
        {
            px[i] = (byte)Math.Clamp(Math.Round(mean + (px[i] - mean) * k), 0, 255);
        }

        return img;
    }

    private static GrayImage Noise(GrayImage src, double sigma, int seed)
    {
        GrayImage img = src.Clone();
        var rnd = new Random(seed);
        byte[] px = img.Pixels;
        for (int i = 0; i < px.Length; i++)
        {
            // Box–Muller。
            double u1 = 1.0 - rnd.NextDouble();
            double u2 = rnd.NextDouble();
            double v = px[i] + sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            px[i] = (byte)Math.Clamp(Math.Round(v), 0, 255);
        }

        return img;
    }

    /// <summary>纸墨灰度差：第 95 与第 5 百分位之差。</summary>
    private static double Range(GrayImage src)
    {
        int[] hist = Thresholding.Histogram(src);
        int total = src.Pixels.Length;
        int lo = Percentile(hist, total, 0.05);
        int hi = Percentile(hist, total, 0.95);
        return Math.Max(10, hi - lo);
    }

    private static int Percentile(int[] hist, int total, double q)
    {
        long target = (long)(q * total);
        long acc = 0;
        for (int v = 0; v < hist.Length; v++)
        {
            acc += hist[v];
            if (acc > target)
            {
                return v;
            }
        }

        return hist.Length - 1;
    }
}

/// <param name="Margin">总余量（三个方向的最小值，0–4）。</param>
/// <param name="Levels">各方向撑过的级数（contrast / blur / noise）。</param>
/// <param name="Note">说明。</param>
public sealed record MarginResult(int Margin, IReadOnlyDictionary<string, int> Levels, string Note);
