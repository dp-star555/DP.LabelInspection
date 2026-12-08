using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Review;

/// <summary>回归结果分类。</summary>
public enum ERegressionOutcome
{
    /// <summary>确认良品 → 判 OK。</summary>
    CorrectOk,

    /// <summary>确认不良 → 判 NG。</summary>
    CorrectNg,

    /// <summary>确认良品 → 判 NG（误判，影响良率）。</summary>
    FalseReject,

    /// <summary>确认不良 → 判 OK（漏检，最严重）。</summary>
    Escape,

    /// <summary>判复核（不确定，需要人工）。</summary>
    StillReview,

    /// <summary>检测出错（Error）。</summary>
    Error,
}

public sealed record RegressionRow(ReviewCase Case, InspectionReport Report, ERegressionOutcome Outcome);

/// <summary>用当前配方重跑样本库（已确认的复核项），统计误判、漏检与仍需复核的数量。</summary>
public static class RegressionRunner
{
    public static async Task<IReadOnlyList<RegressionRow>> RunAsync(
        LabelInspector inspector,
        InspectionRecipe recipe,
        IEnumerable<ReviewCase> cases,
        Func<ReviewCase, (GrayImage Gray, ColorImage? Color)> load,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var rows = new List<RegressionRow>();
        int n = 0;
        foreach (ReviewCase c in cases.Where(c => c.IsLabeled))
        {
            ct.ThrowIfCancellationRequested();
            (GrayImage gray, ColorImage? color) = await Task.Run(() => load(c), ct).ConfigureAwait(false);
            InspectionReport report = await inspector.InspectAsync(new InspectionRequest(gray, recipe) { Color = color }, ct).ConfigureAwait(false);
            rows.Add(new RegressionRow(c, report, Classify(c.Decision, report.Verdict)));
            progress?.Report(++n);
        }

        return rows;
    }

    public static ERegressionOutcome Classify(EReviewDecision expected, EVerdict actual)
    {
        if (actual == EVerdict.Error)
        {
            return ERegressionOutcome.Error;
        }

        if (actual == EVerdict.Review)
        {
            return ERegressionOutcome.StillReview;
        }

        bool ok = actual == EVerdict.Pass;
        return expected == EReviewDecision.ConfirmedOk
            ? ok ? ERegressionOutcome.CorrectOk : ERegressionOutcome.FalseReject
            : ok ? ERegressionOutcome.Escape : ERegressionOutcome.CorrectNg;
    }
}
