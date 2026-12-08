using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 图形/Logo/固定内容：与参考图配准后做缺墨/多墨比对。
/// 边缘 1 像素容差带内的差异不计（抗亚像素错位与轻微增益），只统计深入笔画或背景的差异块。
/// 无参考图时只评估反差与锐度并注明。
/// </summary>
public sealed class GraphicGrader
{
    private readonly GradingProfile _p;

    public GraphicGrader(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    public QualityResult Grade(GrayImage image, ImageRect rect, string? referenceEncoded, int searchRadius, int maxDefectArea, List<Finding> findings)
    {
        var res = new QualityResult { Method = "图形比对（参考图配准 + 缺墨/多墨）" };
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(r);
        int[] hist = Thresholding.Histogram(crop);
        int lo = Thresholding.Percentile(hist, 0.05);
        int hi = Thresholding.Percentile(hist, 0.95);
        double contrast = _p.Reflectance(hi) - _p.Reflectance(lo);
        res.Metrics.Add(new QualityMetric("contrast", "反差", Math.Round(contrast, 1), _p.SymbolContrast.Continuous(contrast), "%"));

        if (string.IsNullOrEmpty(referenceEncoded))
        {
            res.Method = "图形（无参考图，仅反差）";
            res.Metrics.Add(new QualityMetric("defects", "缺墨/多墨", 0, 0, "", applicable: false) { Note = "未采集参考图" });
            res.Grade = res.Metrics[0].Grade;
            res.LimitingMetric = "contrast";
            return res;
        }

        GrayImage reference = ImageOps.DecodeReference(referenceEncoded);
        MatchResult match = TemplateMatcher.Search(image, reference, rect.X, rect.Y, Math.Max(0, searchRadius));
        if (match.Score <= -1)
        {
            findings.Add(new Finding("graphic_align_failed", EVerdict.Fail, "参考图配准失败（区域越界或参考图无纹理）", r));
            res.Metrics.Add(new QualityMetric("correlation", "相关度", 0, 0));
            return res;
        }

        res.Metrics.Add(new QualityMetric("correlation", "相关度 NCC", Math.Round(match.Score, 3), _p.GraphicCorrelation.Continuous(match.Score)));
        var aligned = new ImageRect(match.X, match.Y, reference.Width, reference.Height);
        GrayImage actual = image.Crop(aligned);
        int t = Thresholding.Otsu(Thresholding.Histogram(reference));
        BinaryMask refInk = Thresholding.Global(reference, t);
        BinaryMask actInk = Thresholding.Global(actual, t);
        BinaryMask refCore = Morphology.Erode(refInk, 3, 3);
        BinaryMask refHalo = Morphology.Dilate(refInk, 3, 3);
        var missing = new BinaryMask(reference.Width, reference.Height);
        var extra = new BinaryMask(reference.Width, reference.Height);
        for (int i = 0; i < missing.Data.Length; i++)
        {
            missing.Data[i] = refCore.Data[i] && !actInk.Data[i];
            extra.Data[i] = actInk.Data[i] && !refHalo.Data[i];
        }

        List<Blob> miss = ConnectedComponents.Find(missing, 2);
        List<Blob> ext = ConnectedComponents.Find(extra, 2);
        int maxMiss = miss.Count == 0 ? 0 : miss.Max(b => b.Area);
        int maxExt = ext.Count == 0 ? 0 : ext.Max(b => b.Area);
        double missGrade = _p.DefectAreaRatio.Continuous((double)maxMiss / Math.Max(1, maxDefectArea));
        double extGrade = _p.DefectAreaRatio.Continuous((double)maxExt / Math.Max(1, maxDefectArea));
        res.Metrics.Add(new QualityMetric("missing_ink", "最大缺墨", maxMiss, missGrade, "px"));
        res.Metrics.Add(new QualityMetric("extra_ink", "最大多墨", maxExt, extGrade, "px"));
        res.Metrics.Add(new QualityMetric("offset", "配准偏移", Math.Abs(match.X - rect.X) + Math.Abs(match.Y - rect.Y), 4, "px") { Informational = true });
        foreach (Blob b in miss.Where(b => b.Area > maxDefectArea).OrderByDescending(b => b.Area).Take(10))
        {
            findings.Add(new Finding("graphic_missing_ink", EVerdict.Fail, $"缺墨 {b.Area}px", b.Bounds.Offset(aligned.X, aligned.Y)));
        }

        foreach (Blob b in ext.Where(b => b.Area > maxDefectArea).OrderByDescending(b => b.Area).Take(10))
        {
            findings.Add(new Finding("graphic_extra_ink", EVerdict.Fail, $"多墨 {b.Area}px", b.Bounds.Offset(aligned.X, aligned.Y)));
        }

        QualityMetric worst = res.Metrics.Where(m => m.Applicable && !m.Informational).OrderBy(m => m.Grade).First();
        res.Grade = worst.Grade;
        res.LimitingMetric = worst.Key;
        return res;
    }
}
