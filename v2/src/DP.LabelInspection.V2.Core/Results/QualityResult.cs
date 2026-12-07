using System.Collections.Generic;

namespace DP.LabelInspection.V2.Results;

/// <summary>区域质量评分结果。</summary>
public sealed class QualityResult
{
    /// <summary>评分方法说明，例如“ISO/IEC 15416 近似”。</summary>
    public string Method { get; set; } = "";

    /// <summary>综合 0–4 分。</summary>
    public double Grade { get; set; }

    public EGrade Letter
    {
        get { return GradeScale.ToLetter(Grade); }
    }

    /// <summary>0–100 分，便于产线展示与趋势统计。</summary>
    public double Score
    {
        get { return GradeScale.ToScore(Grade); }
    }

    public List<QualityMetric> Metrics { get; set; } = new();

    /// <summary>综合等级由哪个参数决定（最差项）。</summary>
    public string? LimitingMetric { get; set; }

    /// <summary>追加参数后按“最差项决定”重新计算综合等级。</summary>
    public void AddAndRecompute(QualityMetric metric)
    {
        Metrics.Add(metric);
        QualityMetric? worst = null;
        foreach (QualityMetric m in Metrics)
        {
            if (m.Applicable && !m.Informational && (worst == null || m.Grade < worst.Grade))
            {
                worst = m;
            }
        }

        if (worst != null)
        {
            Grade = worst.Grade;
            LimitingMetric = worst.Key;
        }
    }
}
