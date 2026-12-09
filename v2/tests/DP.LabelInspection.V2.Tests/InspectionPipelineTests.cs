using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

public class InspectionPipelineTests
{
    private readonly ITestOutputHelper _out;

    public InspectionPipelineTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private void Dump(InspectionReport r)
    {
        _out.WriteLine($"verdict={r.Verdict} zones={r.Zones.Count} {r.ElapsedMs}ms offset=({r.OffsetX},{r.OffsetY})");
        foreach (ZoneResult z in r.Zones)
        {
            _out.WriteLine($" [{z.Verdict}] {z.Name} {z.Kind} {z.Rect} text='{z.Recognition?.Text}' conf={z.Recognition?.Confidence:F2} q={z.Quality?.Letter}/{z.Quality?.Score} ({z.Quality?.LimitingMetric})");
            foreach (Finding f in z.Findings)
            {
                _out.WriteLine("     " + f);
            }
        }

        foreach (BindingResult b in r.Bindings)
        {
            _out.WriteLine($" binding [{b.Verdict}] {b.BindingName} zone={b.ZoneId} exp='{b.Expected}' act='{b.Actual}' {b.Code} {b.Message}");
        }

        foreach (Finding f in r.Findings)
        {
            _out.WriteLine(" global " + f);
        }
    }

    private static InspectionRecipe ManualRecipe(StandardLayout l)
    {
        var recipe = new InspectionRecipe { Name = "t", ImageWidth = 900, ImageHeight = 600, ZoningMode = EZoningMode.Manual };
        recipe.Zones.Add(new Zone { Id = "bar", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = l.Barcode.Inflate(6, 4) });
        recipe.Zones.Add(new Zone { Id = "hri", Name = "人读", Kind = EZoneKind.Text, Rect = l.Hri.Inflate(6, 6) });
        recipe.Zones.Add(new Zone { Id = "qr", Name = "QR", Kind = EZoneKind.QrCode, Rect = l.Qr.Inflate(8, 8) });
        recipe.Zones.Add(new Zone { Id = "lines", Name = "文字", Kind = EZoneKind.Text, Rect = ImageRect.FromBounds(50, 290, 600, 420) });
        recipe.Zones.Add(new Zone { Id = "blank", Name = "空白", Kind = EZoneKind.Blank, Rect = new ImageRect(600, 300, 250, 200) });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "bar", SourceKey = "PartNo" });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "hri", Source = EBindingSource.Zone, SourceKey = "bar" });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "qr", SourceKey = "Serial" });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "lines", SourceKey = "Lot", Match = EMatchMode.Contains });
        return recipe;
    }

    private static JobData Job(string part = "AB12345", string serial = "SN-0001", string lot = "LOT-2024")
    {
        return new JobData("J1", new Dictionary<string, string> { ["PartNo"] = part, ["Serial"] = serial, ["Lot"] = lot });
    }

    [Fact]
    public async Task Manual_mode_all_good_passes()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        LabelFactory.AddNoise(img, 6);
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job()));
        Dump(r);
        Assert.Equal(EVerdict.Pass, r.Verdict);
        Assert.Equal("AB12345", r.Zones.Single(z => z.ZoneId == "bar").Recognition!.Text);
        Assert.Equal("PN AB12345\nLOT-2024", r.Zones.Single(z => z.ZoneId == "lines").Recognition!.Text);
        Assert.All(r.Zones, z => Assert.NotNull(z.Quality));
    }

    [Fact]
    public async Task Manual_mode_wrong_job_data_fails_binding()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job(serial: "SN-0002")));
        Dump(r);
        Assert.Equal(EVerdict.Fail, r.Verdict);
        BindingResult b = r.Bindings.Single(b => b.ZoneId == "qr");
        Assert.Equal("binding_mismatch", b.Code);
        Assert.All(r.Bindings.Where(b => b.ZoneId != "qr"), x => Assert.Equal(EVerdict.Pass, x.Verdict));
    }

    [Fact]
    public async Task Missing_job_data_follows_policy()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = ManualRecipe(l);
        recipe.Policy.MissingJobData = EVerdict.Review;
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
        Assert.Equal(EVerdict.Review, r.Verdict);
        Assert.Equal(3, r.Bindings.Count(b => b.Code == "job_data_missing"));
    }

    [Fact]
    public async Task Hri_mismatch_detected_by_cross_check()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard(hri: "AB12346");
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job()));
        Dump(r);
        Assert.Equal(EVerdict.Fail, r.Bindings.Single(b => b.ZoneId == "hri").Verdict);
    }

    [Fact]
    public async Task Blank_zone_spot_fails_only_that_zone()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        LabelFactory.FillRect(img, new ImageRect(700, 400, 6, 6), 40);
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job()));
        Assert.Equal(EVerdict.Fail, r.Zones.Single(z => z.ZoneId == "blank").Verdict);
        Assert.All(r.Zones.Where(z => z.ZoneId != "blank"), z => Assert.Equal(EVerdict.Pass, z.Verdict));
    }

    [Fact]
    public async Task Auto_mode_binds_job_fields_by_content()
    {
        (GrayImage img, _) = LabelFactory.Standard();
        var recipe = new InspectionRecipe { ZoningMode = EZoningMode.Auto };
        recipe.Bindings.Add(new FieldBinding { SourceKey = "PartNo", ExpectedKind = EZoneKind.Barcode1D });
        recipe.Bindings.Add(new FieldBinding { SourceKey = "Serial" });
        recipe.Bindings.Add(new FieldBinding { SourceKey = "Lot" });
        recipe.Bindings.Add(new FieldBinding { SourceKey = "PartNo", Name = "PN文字", Match = EMatchMode.Contains, ExpectedKind = EZoneKind.Text, ExtractPattern = "^PN (.*)$" });
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe, Job()));
        Dump(r);
        Assert.Equal(EVerdict.Pass, r.Verdict);
        Assert.All(r.Bindings.Where(b => b.Source.StartsWith("job:")), b => Assert.True(b.AutoAssigned && b.Verdict == EVerdict.Pass));
        Assert.Contains(r.Bindings, b => b.Code == "hri_match");
    }

    [Fact]
    public async Task Auto_mode_misprint_and_missing_field()
    {
        (GrayImage img, _) = LabelFactory.Standard(lot: "LOT-2025");
        var recipe = new InspectionRecipe { ZoningMode = EZoningMode.Auto };
        recipe.Bindings.Add(new FieldBinding { SourceKey = "Lot" });
        recipe.Bindings.Add(new FieldBinding { SourceKey = "Extra" });
        var job = new JobData("J2", new Dictionary<string, string> { ["Lot"] = "LOT-2024", ["Extra"] = "ZZZZZZZZ" });
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe, job));
        Dump(r);
        Assert.Equal(EVerdict.Fail, r.Verdict);
        Assert.Equal("binding_mismatch", r.Bindings.Single(b => b.Source == "job:Lot").Code);
        Assert.Equal("binding_not_found", r.Bindings.Single(b => b.Source == "job:Extra").Code);
    }

    [Fact]
    public async Task Hybrid_mode_detects_objects_outside_manual_zones()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var recipe = new InspectionRecipe { ZoningMode = EZoningMode.Hybrid, ImageWidth = 900, ImageHeight = 600 };
        recipe.Zones.Add(new Zone { Id = "qr", Kind = EZoneKind.QrCode, Rect = l.Qr.Inflate(8, 8) });
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
        Dump(r);
        Assert.Single(r.Zones, z => z.Origin == EZoneOrigin.Manual);
        Assert.DoesNotContain(r.Zones, z => z.Origin == EZoneOrigin.Auto && z.Kind == EZoneKind.QrCode);
        Assert.Contains(r.Zones, z => z.Origin == EZoneOrigin.Auto && z.Kind == EZoneKind.Barcode1D);
    }

    [Fact]
    public async Task Auto_kind_zone_is_classified()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var recipe = new InspectionRecipe { ImageWidth = 900, ImageHeight = 600 };
        recipe.Zones.Add(new Zone { Id = "a", Kind = EZoneKind.Auto, Rect = l.Qr.Inflate(8, 8) });
        recipe.Zones.Add(new Zone { Id = "b", Kind = EZoneKind.Auto, Rect = l.Line2.Inflate(8, 8) });
        recipe.Zones.Add(new Zone { Id = "c", Kind = EZoneKind.Auto, Rect = new ImageRect(600, 300, 200, 150) });
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
        Dump(r);
        Assert.Equal(EZoneKind.QrCode, r.Zones.Single(z => z.ZoneId == "a").Kind);
        Assert.Equal(EZoneKind.Text, r.Zones.Single(z => z.ZoneId == "b").Kind);
        Assert.Equal(EZoneKind.Blank, r.Zones.Single(z => z.ZoneId == "c").Kind);
        Assert.Equal("SN-0001", r.Zones.Single(z => z.ZoneId == "a").Recognition!.Text);
    }

    [Fact]
    public async Task Anchor_corrects_label_shift()
    {
        (GrayImage reference, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = ManualRecipe(l);
        recipe.Anchor = new AnchorSettings { Enabled = true, Rect = l.Qr, Template = ImageOps.EncodeReference(reference.Crop(l.Qr)), SearchRadius = 30 };
        // 平移 (17, -9)
        GrayImage shifted = LabelFactory.Blank();
        for (int y = 0; y < 600; y++)
        {
            for (int x = 0; x < 900; x++)
            {
                int sx = x - 17;
                int sy = y + 9;
                if (sx >= 0 && sy >= 0 && sx < 900 && sy < 600)
                {
                    shifted[x, y] = reference[sx, sy];
                }
            }
        }

        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(shifted, recipe, Job()));
        Dump(r);
        Assert.Equal(17, r.OffsetX);
        Assert.Equal(-9, r.OffsetY);
        Assert.Equal(EVerdict.Pass, r.Verdict);
    }

    [Fact]
    public async Task Missing_anchor_stops_with_fail()
    {
        (GrayImage reference, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = ManualRecipe(l);
        recipe.Anchor = new AnchorSettings { Enabled = true, Rect = l.Qr, Template = ImageOps.EncodeReference(reference.Crop(l.Qr)), SearchRadius = 20 };
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(LabelFactory.Blank(), recipe, Job()));
        Assert.Equal(EVerdict.Fail, r.Verdict);
        Assert.Contains(r.Findings, f => f.Code == "anchor_not_found");
        Assert.Empty(r.Zones);
    }

    [Fact]
    public async Task Engine_failure_isolated_to_zone()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = new ThrowingRecognizer() };
        InspectionReport r = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job()));
        Dump(r);
        Assert.Equal(EVerdict.Error, r.Verdict);
        Assert.Equal(EVerdict.Error, r.Zones.Single(z => z.ZoneId == "lines").Verdict);
        Assert.Equal(EVerdict.Pass, r.Zones.Single(z => z.ZoneId == "qr").Verdict);
    }

    [Fact]
    public async Task Missing_ocr_engine_is_explicit_error()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() };
        InspectionReport r = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, ManualRecipe(l), Job()));
        Assert.Contains(r.Zones.Single(z => z.ZoneId == "lines").Findings, f => f.Code == "ocr_unavailable");
    }

    [Fact]
    public async Task Slow_zone_times_out_without_blocking_others()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = ManualRecipe(l);
        recipe.Policy.ZoneTimeoutMs = 300;
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = new SlowRecognizer() };
        InspectionReport r = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, recipe, Job()));
        Assert.Contains(r.Zones.Single(z => z.ZoneId == "lines").Findings, f => f.Code == "zone_timeout");
        Assert.Equal(EVerdict.Pass, r.Zones.Single(z => z.ZoneId == "qr").Verdict);
        Assert.True(r.ElapsedMs < 3000);
    }

    [Fact]
    public async Task Invalid_recipe_returns_error_report()
    {
        var recipe = new InspectionRecipe();
        recipe.Zones.Add(new Zone { Id = "x", Kind = EZoneKind.Text, Rect = new ImageRect(0, 0, 50, 20), Tasks = EZoneTasks.Grade, Content = new ContentRule { Pattern = "^A$" } });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "nope", SourceKey = "a" });
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(LabelFactory.Blank(), recipe));
        Assert.Equal(EVerdict.Error, r.Verdict);
        Assert.True(r.Findings.Count >= 2);
    }

    [Fact]
    public async Task Image_size_mismatch_is_error()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = ManualRecipe(l);
        recipe.ImageWidth = 1000;
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe, Job()));
        Assert.Contains(r.Findings, f => f.Code == "image_size_mismatch");
    }

    private sealed class ThrowingRecognizer : ITextRecognizer
    {
        public string Name
        {
            get { return "throw"; }
        }

        public TextRecognition Recognize(GrayImage lineImage, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("模型崩溃");
        }
    }

    private sealed class SlowRecognizer : ITextRecognizer
    {
        public string Name
        {
            get { return "slow"; }
        }

        public TextRecognition Recognize(GrayImage lineImage, CancellationToken cancellationToken)
        {
            Thread.Sleep(2000);
            return new TextRecognition();
        }
    }
}
