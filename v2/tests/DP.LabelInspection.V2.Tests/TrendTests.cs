using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Trends;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

/// <summary>质量趋势预警。</summary>
public class TrendTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dpli-trend-" + Guid.NewGuid().ToString("N"));

    public TrendTests(ITestOutputHelper output)
    {
        _out = output;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static InspectionRecipe Recipe()
    {
        var r = new InspectionRecipe { Name = "趋势/测试" };
        r.Zones.Add(new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D });
        return r;
    }

    /// <summary>构造一张报告：一个一维码区，符号反差 sc(%)，宽高比 aspect。</summary>
    private static InspectionReport Report(double sc, double aspect = 3.0, bool imagingProblem = false)
    {
        var q = new QualityResult();
        q.Metrics.Add(new QualityMetric("symbol_contrast", "符号反差 SC", sc, 0, "%"));
        q.Metrics.Add(new QualityMetric("symbol_aspect", "宽高比", aspect, 4) { Informational = true });
        q.Grade = Quality.GradingProfile.Default.SymbolContrast.Continuous(sc);
        var report = new InspectionReport { ImageWidth = 1000, ImageHeight = 800 };
        report.Zones.Add(new ZoneResult { ZoneId = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Quality = q, Verdict = EVerdict.Pass });
        if (imagingProblem)
        {
            report.Findings.Add(new Finding("image_glare", EVerdict.Review, "反光"));
        }

        return report;
    }

    private static List<TrendAlert> Feed(QualityTrendMonitor m, InspectionRecipe recipe, IEnumerable<InspectionReport> reports)
    {
        List<TrendAlert> last = new();
        foreach (InspectionReport r in reports)
        {
            last = m.Observe(r, recipe).ToList();
        }

        return last;
    }

    [Fact]
    public void Stable_quality_raises_no_alert()
    {
        var m = new QualityTrendMonitor();
        var rnd = new Random(1);
        List<TrendAlert> alerts = Feed(m, Recipe(), Enumerable.Range(0, 200).Select(_ => Report(80 + rnd.NextDouble() * 6 - 3)));
        Assert.Empty(alerts);
        Assert.True(m.Summary(Recipe()).BaselineReady);
    }

    [Fact]
    public void Contrast_drop_is_reported_before_labels_fail()
    {
        var m = new QualityTrendMonitor();
        InspectionRecipe recipe = Recipe();
        Feed(m, recipe, Enumerable.Range(0, 30).Select(_ => Report(80)));
        // 反差从 80% 慢慢掉到 50%（仍是 C 级以上，单张还合格）。
        List<TrendAlert> alerts = new();
        int firstAlertAt = -1;
        for (int i = 0; i < 60; i++)
        {
            alerts = m.Observe(Report(80 - i * 0.5), recipe).ToList();
            if (firstAlertAt < 0 && alerts.Count > 0)
            {
                firstAlertAt = i;
                foreach (TrendAlert a in alerts)
                {
                    _out.WriteLine($"#{i} {a.Kind} new={a.IsNew} {a}");
                }
            }
        }

        Assert.True(firstAlertAt >= 0, "应出现预警");
        Assert.Contains(alerts, a => a.MetricKey == "symbol_contrast" && a.Hint!.Contains("色带"));
        Assert.All(alerts, a => Assert.False(a.IsNew && alerts.Count(b => b.MetricKey == a.MetricKey) > 1));
    }

    [Fact]
    public void Alert_is_new_only_once()
    {
        var m = new QualityTrendMonitor();
        InspectionRecipe recipe = Recipe();
        Feed(m, recipe, Enumerable.Range(0, 30).Select(_ => Report(80)));
        Feed(m, recipe, Enumerable.Range(0, 19).Select(_ => Report(80)));
        // 窗口平均掉过阈值的那一张出现新预警，之后保持但不再是“新”的。
        List<TrendAlert> seq = new();
        int newCount = 0;
        for (int i = 0; i < 25; i++)
        {
            seq = m.Observe(Report(20), recipe).Where(a => a.MetricKey == "symbol_contrast").ToList();
            newCount += seq.Count(a => a.IsNew);
        }

        Assert.Equal(1, newCount);
        List<TrendAlert> later = m.Observe(Report(20), recipe).ToList();
        Assert.Contains(later, a => a.MetricKey == "symbol_contrast");
        Assert.All(later, a => Assert.False(a.IsNew));
    }

    [Fact]
    public void Aspect_drift_flags_horizontal_compression()
    {
        var m = new QualityTrendMonitor();
        InspectionRecipe recipe = Recipe();
        Feed(m, recipe, Enumerable.Range(0, 30).Select(_ => Report(80, 3.0)));
        List<TrendAlert> alerts = Feed(m, recipe, Enumerable.Range(0, 20).Select(_ => Report(80, 2.8)));
        TrendAlert a = Assert.Single(alerts);
        Assert.Equal("symbol_aspect", a.MetricKey);
        Assert.Equal(ETrendAlertKind.Drift, a.Kind);
        Assert.Contains("走纸", a.Hint);
    }

    [Fact]
    public void Imaging_problems_are_not_counted()
    {
        var m = new QualityTrendMonitor();
        InspectionRecipe recipe = Recipe();
        Feed(m, recipe, Enumerable.Range(0, 30).Select(_ => Report(80)));
        List<TrendAlert> alerts = Feed(m, recipe, Enumerable.Range(0, 30).Select(_ => Report(20, imagingProblem: true)));
        Assert.Empty(alerts);
        Assert.Equal(30, m.Summary(recipe).Skipped);
    }

    [Fact]
    public void State_survives_restart_and_reset_clears_it()
    {
        InspectionRecipe recipe = Recipe();
        var m1 = new QualityTrendMonitor(_dir) { SaveEvery = 5 };
        Feed(m1, recipe, Enumerable.Range(0, 30).Select(_ => Report(80)));
        m1.Flush();

        var m2 = new QualityTrendMonitor(_dir);
        Assert.True(m2.Summary(recipe).BaselineReady);
        List<TrendAlert> alerts = Feed(m2, recipe, Enumerable.Range(0, 20).Select(_ => Report(30)));
        Assert.Contains(alerts, a => a.MetricKey == "symbol_contrast");

        m2.Reset(recipe.Name);
        Assert.False(new QualityTrendMonitor(_dir).Summary(recipe).BaselineReady);
    }

    [Fact]
    public void Disabled_trend_records_nothing()
    {
        var m = new QualityTrendMonitor();
        InspectionRecipe recipe = Recipe();
        recipe.Trend.Enabled = false;
        Feed(m, recipe, Enumerable.Range(0, 60).Select(i => Report(80 - i)));
        Assert.Equal(0, m.Summary(recipe).Observed);
    }

    [Fact]
    public async Task Fading_ink_on_real_pipeline_warns_while_labels_still_pass()
    {
        var recipe = new InspectionRecipe { Name = "fade", ImageWidth = 600, ImageHeight = 300, ZoningMode = EZoningMode.Manual };
        recipe.Trend.BaselineCount = 10;
        recipe.Trend.Window = 8;
        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = new ImageRect(60, 80, 400, 120) };
        recipe.Zones.Add(zone);
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        var monitor = new QualityTrendMonitor();
        bool warnedWhilePassing = false;
        for (int i = 0; i < 30; i++)
        {
            // 前 10 张墨色正常，之后墨色逐渐变淡（模拟色带将尽）。
            byte ink = (byte)(i < 10 ? 25 : Math.Min(150, 25 + (i - 10) * 6));
            GrayImage img = LabelFactory.Blank(600, 300);
            LabelFactory.DrawCode128(img, "AB12345678", 100, 100, 3, 80, ink);
            LabelFactory.AddNoise(img, 3, i);
            InspectionReport r = await inspector.InspectAsync(new InspectionRequest(img, recipe));
            IReadOnlyList<TrendAlert> alerts = monitor.Observe(r, recipe);
            ZoneResult z = r.Zones.Single(z => z.ZoneId == "b");
            if (alerts.Count > 0)
            {
                _out.WriteLine($"#{i} ink={ink} {z.Verdict} {z.Quality?.Letter} {string.Join(" | ", alerts)}");
            }

            if (alerts.Count > 0 && z.Verdict == EVerdict.Pass)
            {
                warnedWhilePassing = true;
            }
        }

        Assert.True(warnedWhilePassing);
    }
}
