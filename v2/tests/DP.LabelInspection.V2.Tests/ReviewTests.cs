using System;
using System.IO;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Review;
using DP.LabelInspection.V2.Zones;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

public class ReviewTests
{
    [Fact]
    public void Store_saves_image_and_decision_roundtrip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "review-" + Guid.NewGuid().ToString("N"));
        try
        {
            var gray = new GrayImage(37, 21);
            for (int i = 0; i < gray.Pixels.Length; i++)
            {
                gray.Pixels[i] = (byte)(i * 7);
            }

            var report = new InspectionReport { RecipeName = "r", Verdict = EVerdict.Review };
            report.Zones.Add(new ZoneResult { Name = "z1", Findings = { new Finding("quality_marginal", EVerdict.Review, "接近下限") } });
            var store = new ReviewStore(dir);
            ReviewCase c = store.Add(report, gray, null, null, "test")!;
            Assert.Single(c.Reasons);
            Assert.Equal("z1", c.Reasons[0].Zone);

            (GrayImage back, ColorImage? color) = ImageFile.LoadBmp(store.ImagePath(c));
            Assert.Null(color);
            Assert.Equal(gray.Pixels, back.Pixels);

            store.Decide(c, EReviewDecision.ConfirmedOk, "纸面纹理");
            ReviewCase loaded = Assert.Single(new ReviewStore(dir).List());
            Assert.Equal(EReviewDecision.ConfirmedOk, loaded.Decision);
            Assert.Equal("纸面纹理", loaded.DecisionNote);
            Assert.NotNull(loaded.Report);
            Assert.Equal(0, store.CountPending());

            store.MaxPending = 0;
            Assert.Null(store.Add(report, gray, null, null, "test"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void Color_bmp_roundtrip()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bmp");
        try
        {
            var rgb = new byte[5 * 3 * 3];
            for (int i = 0; i < rgb.Length; i++)
            {
                rgb[i] = (byte)(i * 11);
            }

            var img = new ColorImage(5, 3, rgb);
            ImageFile.SaveBmp(img, path);
            (GrayImage gray, ColorImage? back) = ImageFile.LoadBmp(path);
            Assert.Equal(rgb, back!.Pixels);
            Assert.Equal(img.ToGray().Pixels, gray.Pixels);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Relax_keeps_thresholds_monotonic()
    {
        var higher = new GradeThresholds(0.70, 0.60, 0.50, 0.40, true);
        GradeThresholds r = ThresholdAdvisor.Relax(higher, 2, 0.45);
        Assert.True(r.Discrete(0.45) >= 2);
        Assert.True(r.A >= r.B && r.B >= r.C && r.C >= r.D);
        Assert.Equal(0.70, r.A);

        var lower = new GradeThresholds(0.01, 0.03, 0.06, 0.10, false);
        GradeThresholds l = ThresholdAdvisor.Relax(lower, 2, 0.08);
        Assert.True(l.Discrete(0.08) >= 2);
        Assert.True(l.A <= l.B && l.B <= l.C && l.C <= l.D);
    }

    private static RegressionRow Row(EReviewDecision decision, double modulation, EVerdict verdict)
    {
        var report = new InspectionReport { Verdict = verdict };
        var zone = new ZoneResult { ZoneId = "bar", Kind = EZoneKind.Barcode1D, Quality = new QualityResult() };
        zone.Quality.AddAndRecompute(new QualityMetric("modulation", "调制比", modulation, 0));
        report.Zones.Add(zone);
        var c = new ReviewCase { Id = Guid.NewGuid().ToString("N"), Decision = decision };
        return new RegressionRow(c, report, RegressionRunner.Classify(decision, verdict));
    }

    [Fact]
    public void Advisor_suggests_relaxing_and_flags_conflicts()
    {
        var recipe = new InspectionRecipe();
        recipe.Zones.Add(new Zone { Id = "bar", Kind = EZoneKind.Barcode1D, Options = { MinGrade = EGrade.C } });

        // 两个确认良品的调制比 0.46 / 0.48（C 边界 0.50）→ 建议把 C 放到 0.46 以下，且不影响 NG（0.30）。
        var rows = new[]
        {
            Row(EReviewDecision.ConfirmedOk, 0.46, EVerdict.Fail),
            Row(EReviewDecision.ConfirmedOk, 0.48, EVerdict.Review),
            Row(EReviewDecision.ConfirmedNg, 0.30, EVerdict.Fail),
        };
        ThresholdSuggestion s = Assert.Single(ThresholdAdvisor.Suggest(recipe, rows));
        Assert.Equal("modulation", s.Entry.MetricKey);
        Assert.Equal(2, s.OkCasesFixed);
        Assert.False(s.HasConflict);
        Assert.True(s.Suggested.C <= 0.46);

        // 已确认的不良品调制比 0.47，放宽到 0.46 会把它放过 → 冲突。
        var conflict = rows.Append(Row(EReviewDecision.ConfirmedNg, 0.47, EVerdict.Fail)).ToArray();
        Assert.True(Assert.Single(ThresholdAdvisor.Suggest(recipe, conflict)).HasConflict);
    }

    [Fact]
    public void Regression_outcomes()
    {
        Assert.Equal(ERegressionOutcome.FalseReject, RegressionRunner.Classify(EReviewDecision.ConfirmedOk, EVerdict.Fail));
        Assert.Equal(ERegressionOutcome.Escape, RegressionRunner.Classify(EReviewDecision.ConfirmedNg, EVerdict.Pass));
        Assert.Equal(ERegressionOutcome.StillReview, RegressionRunner.Classify(EReviewDecision.ConfirmedNg, EVerdict.Review));
        Assert.Equal(ERegressionOutcome.CorrectOk, RegressionRunner.Classify(EReviewDecision.ConfirmedOk, EVerdict.Pass));
    }
}
