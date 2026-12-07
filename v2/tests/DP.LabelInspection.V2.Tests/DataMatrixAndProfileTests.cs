using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

public class DataMatrixAndProfileTests
{
    private readonly ITestOutputHelper _out;

    public DataMatrixAndProfileTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private void Dump(QualityResult q)
    {
        _out.WriteLine($"{q.Method} grade={q.Grade:F2} {q.Letter} limiting={q.LimitingMetric}");
        foreach (QualityMetric m in q.Metrics)
        {
            _out.WriteLine($"  {m.Key,-22} {m.Value,10:F3} {m.Unit,-8} grade={m.Grade:F2} {m.Note}");
        }
    }

    private QualityResult GradeDm(GrayImage img, ImageRect r)
    {
        BarcodeReading? reading = new ZxingBarcodeReader().Read(img, EZoneKind.DataMatrix, default).FirstOrDefault();
        _out.WriteLine("decoded=" + reading?.Text);
        QualityResult q = new MatrixCodeGrader().Grade(img, r.Inflate(10, 10), reading, reading != null, true, new List<Finding>(), expectDataMatrix: true);
        Dump(q);
        return q;
    }

    [Fact]
    public void Clean_datamatrix_grades_A_with_grid()
    {
        GrayImage img = LabelFactory.Blank(400, 400);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "DM-12345-ABC", 100, 100);
        QualityResult q = GradeDm(img, r);
        Assert.Contains("DataMatrix 模块网格", q.Method);
        Assert.Equal(EGrade.A, q.Letter);
    }

    [Fact]
    public void Rotated_datamatrix_still_gridded()
    {
        GrayImage img = LabelFactory.Blank(400, 400);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "DM-12345-ABC", 100, 120);
        GrayImage rot = LabelFactory.Rotate90(img);
        var rr = new ImageRect(400 - r.Bottom, r.X, r.Height, r.Width);
        QualityResult q = GradeDm(rot, rr);
        Assert.Contains("DataMatrix 模块网格", q.Method);
        Assert.Equal(EGrade.A, q.Letter);
    }

    [Fact]
    public void Damaged_L_edge_lowers_fixed_pattern()
    {
        GrayImage img = LabelFactory.Blank(400, 400);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "DM-12345-ABC", 100, 100);
        LabelFactory.FillRect(img, new ImageRect(r.X + 6 * 4, r.Bottom - 6, 12, 6), 235);
        QualityResult q = GradeDm(img, r);
        // 打掉 L 边底行 2 个模块
        Assert.Equal(2, q.Metrics.Single(m => m.Key == "fixed_pattern_damage").Value);
        Assert.True(q.Grade <= 2);
    }

    [Fact]
    public void Calibration_changes_reflectance_scale()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100, ink: 90);
        QualityResult raw = new LinearBarcodeGrader().Grade(img, r, true, EBarcodeSymbology.Code128, false, new List<Finding>());
        var profile = new GradingProfile();
        profile.Calibration = new ReflectanceCalibration { Enabled = true, MeasuredDark = 90, MeasuredLight = 235, ReferenceDark = 5, ReferenceLight = 85 };
        QualityResult cal = new LinearBarcodeGrader(profile).Grade(img, r, true, EBarcodeSymbology.Code128, false, new List<Finding>());
        double scRaw = raw.Metrics.Single(m => m.Key == "symbol_contrast").Value;
        double scCal = cal.Metrics.Single(m => m.Key == "symbol_contrast").Value;
        Assert.InRange(scRaw, 55, 58);
        Assert.InRange(scCal, 79, 81);
    }

    [Fact]
    public void Custom_thresholds_roundtrip_and_apply()
    {
        var recipe = new InspectionRecipe();
        recipe.Grading.SymbolContrast = new GradeThresholds(90, 85, 80, 75, true);
        InspectionRecipe back = RecipeStore.Deserialize(RecipeStore.Serialize(recipe));
        Assert.Equal(90, back.Grading.SymbolContrast.A);
        Assert.True(back.Grading.SymbolContrast.HigherIsBetter);

        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100);
        QualityResult q = new LinearBarcodeGrader(back.Grading).Grade(img, r, true, EBarcodeSymbology.Code128, false, new List<Finding>());
        // SC≈82%：在自定义阈值 90/85/80/75 下为 C
        Assert.Equal(2, q.Metrics.Single(m => m.Key == "symbol_contrast").Grade);
    }
}

public class DataMatrixPipelineTests
{
    private readonly ITestOutputHelper _out;

    public DataMatrixPipelineTests(ITestOutputHelper output)
    {
        _out = output;
    }

    [Fact]
    public async System.Threading.Tasks.Task Auto_zoning_finds_and_reads_datamatrix()
    {
        (GrayImage img, _) = LabelFactory.Standard();
        LabelFactory.DrawDataMatrix(img, "DM-777", 650, 330, module: 5);
        var recipe = new InspectionRecipe { ZoningMode = EZoningMode.Auto };
        InspectionReport r = await new DP.LabelInspection.V2.Inspection.LabelInspector(TestEngines.Create()).InspectAsync(new DP.LabelInspection.V2.Inspection.InspectionRequest(img, recipe));
        foreach (ZoneResult z in r.Zones)
        {
            _out.WriteLine($"{z.ZoneId} {z.Kind} {z.Rect} {z.Recognition?.Text}");
        }

        ZoneResult dm = Assert.Single(r.Zones, z => z.Kind == EZoneKind.DataMatrix);
        Assert.Equal("DM-777", dm.Recognition!.Text);
        Assert.Contains("DataMatrix 模块网格", dm.Quality!.Method);
        Assert.Equal(EVerdict.Pass, dm.Verdict);
    }
}
