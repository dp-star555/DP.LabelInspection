using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Review;

/// <summary>一条阈值建议。</summary>
public sealed record ThresholdSuggestion(
    GradingEntry Entry,
    GradeThresholds Current,
    GradeThresholds Suggested,
    int OkCasesFixed,
    int NgCasesReleased,
    string Explanation)
{
    /// <summary>放宽后会放过已确认的不良品：不建议直接采用。</summary>
    public bool HasConflict
    {
        get { return NgCasesReleased > 0; }
    }
}

/// <summary>
/// 阈值建议：只看“确认良品却因某项质量参数不达标被判复核 / NG”的样本，计算把该参数的等级边界放宽到刚好让这些良品达标的值，
/// 再用确认不良的样本检查：放宽后会不会把不良品放过。有冲突的建议照样列出但标红，由人决定（通常说明该项区分不了好坏，需要换检查方法）。
/// 不做收紧建议：漏检的样本说明缺少能发现它的检查项，单调阈值解决不了。
/// </summary>
public static class ThresholdAdvisor
{
    public static IReadOnlyList<ThresholdSuggestion> Suggest(InspectionRecipe recipe, IReadOnlyList<RegressionRow> rows)
    {
        GradingProfile grading = recipe.Grading;
        var suggestions = new List<ThresholdSuggestion>();
        foreach (GradingEntry entry in GradingCatalog.Entries.Where(e => e.MetricKey.Length > 0))
        {
            GradeThresholds t = entry.Get(grading);
            // 确认良品里该参数不达标的值，以及要求的等级。
            var okFails = new List<(double Value, int Required)>();
            foreach (RegressionRow row in rows.Where(r => r.Case.Decision == EReviewDecision.ConfirmedOk && r.Report.Verdict != EVerdict.Pass))
            {
                foreach ((double v, int req) in Values(recipe, row.Report, entry))
                {
                    if (t.Discrete(v) < req)
                    {
                        okFails.Add((v, req));
                    }
                }
            }

            if (okFails.Count == 0)
            {
                continue;
            }

            GradeThresholds next = t;
            foreach ((double v, int req) in okFails)
            {
                next = Relax(next, req, v);
            }

            int fixedOk = okFails.Count(f => next.Discrete(f.Value) >= f.Required);
            int released = 0;
            foreach (RegressionRow row in rows.Where(r => r.Case.Decision == EReviewDecision.ConfirmedNg))
            {
                if (Values(recipe, row.Report, entry).Any(p => t.Discrete(p.Value) < p.Required && next.Discrete(p.Value) >= p.Required))
                {
                    released++;
                }
            }

            string worst = t.HigherIsBetter ? okFails.Min(f => f.Value).ToString("0.###") : okFails.Max(f => f.Value).ToString("0.###");
            string text = $"{okFails.Count} 个确认良品的 {entry.Name} 不达标（最差 {worst}）"
                + (released > 0 ? $"；放宽后会放过 {released} 张已确认的不良品，说明这一项区分不了好坏，建议换检查方法而不是放宽" : "；放宽后不影响已确认的不良品");
            suggestions.Add(new ThresholdSuggestion(entry, t, next, fixedOk, released, text));
        }

        return suggestions.OrderBy(s => s.HasConflict).ThenByDescending(s => s.OkCasesFixed).ToList();
    }

    /// <summary>报告中该参数在适用区域上的值与各区域要求的离散等级。</summary>
    private static IEnumerable<(double Value, int Required)> Values(InspectionRecipe recipe, InspectionReport report, GradingEntry entry)
    {
        foreach (ZoneResult z in report.Zones)
        {
            if (z.Quality == null || !entry.Applies(z.Kind))
            {
                continue;
            }

            Zone? zone = recipe.Zones.FirstOrDefault(x => x.Id == z.ZoneId);
            int required = (int)(zone?.Options.MinGrade ?? recipe.AutoZoning.DefaultMinGrade);
            foreach (QualityMetric m in z.Quality.Metrics.Where(m => m.Key == entry.MetricKey && m.Applicable && !m.Informational))
            {
                yield return (m.Value, required);
            }
        }
    }

    /// <summary>把等级 <paramref name="grade"/> 的边界放宽到刚好包含 <paramref name="value"/>，并保持 A/B/C/D 单调。</summary>
    public static GradeThresholds Relax(GradeThresholds t, int grade, double value)
    {
        if (grade <= 0)
        {
            return t;
        }

        double margin = Math.Max(Math.Abs(value) * 0.02, 1e-4);
        double[] b = { t.A, t.B, t.C, t.D };
        int idx = 4 - Math.Clamp(grade, 1, 4);
        if (t.HigherIsBetter)
        {
            b[idx] = Math.Min(b[idx], Round(value - margin));
            for (int i = idx + 1; i < 4; i++)
            {
                b[i] = Math.Min(b[i], b[idx]);
            }
        }
        else
        {
            b[idx] = Math.Max(b[idx], Round(value + margin));
            for (int i = idx + 1; i < 4; i++)
            {
                b[i] = Math.Max(b[i], b[idx]);
            }
        }

        return new GradeThresholds(b[0], b[1], b[2], b[3], t.HigherIsBetter);
    }

    private static double Round(double v)
    {
        double mag = Math.Abs(v);
        int digits = mag >= 10 ? 1 : mag >= 1 ? 2 : 4;
        return Math.Round(v, digits);
    }
}
