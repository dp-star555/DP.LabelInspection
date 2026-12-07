using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>空白区：检测污点/飞墨。以区域背景中位数为基准，显著变暗的连通域即污点。</summary>
public sealed class BlankAreaGrader
{
    private readonly GradingProfile _p;

    public BlankAreaGrader(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    /// <summary>污点判定：比背景暗 max(MinDarkness, 背景×RelativeDarkness)。</summary>
    public int MinDarkness { get; init; } = 35;

    public double RelativeDarkness { get; init; } = 0.22;

    public QualityResult Grade(GrayImage image, ImageRect rect, int maxSpotArea, List<Finding> findings)
    {
        var res = new QualityResult { Method = "空白区污点检测" };
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(r);
        int[] hist = Thresholding.Histogram(crop);
        int bg = Thresholding.Percentile(hist, 0.5);
        int t = bg - Math.Max(MinDarkness, (int)(bg * RelativeDarkness));
        BinaryMask mask = Thresholding.Global(crop, t);
        List<Blob> spots = ConnectedComponents.Find(mask, 2);
        int largest = spots.Count == 0 ? 0 : spots.Max(b => b.Area);
        int total = spots.Sum(b => b.Area);
        double ratio = (double)largest / Math.Max(1, maxSpotArea);
        double grade = _p.DefectAreaRatio.Continuous(ratio);
        res.Metrics.Add(new QualityMetric("max_spot_area", "最大污点", largest, grade, "px"));
        res.Metrics.Add(new QualityMetric("spot_count", "污点数", spots.Count, 4) { Informational = true });
        res.Metrics.Add(new QualityMetric("spot_total_area", "污点总面积", total, 4, "px") { Informational = true });
        res.Metrics.Add(new QualityMetric("background", "背景灰度", bg, 4) { Informational = true });
        res.Grade = grade;
        res.LimitingMetric = "max_spot_area";
        foreach (Blob b in spots.Where(b => b.Area > maxSpotArea).OrderByDescending(b => b.Area).Take(20))
        {
            findings.Add(new Finding("blank_spot", EVerdict.Fail, $"空白区污点 {b.Area}px（允许 {maxSpotArea}px）", b.Bounds.Offset(r.X, r.Y)));
        }

        return res;
    }
}
