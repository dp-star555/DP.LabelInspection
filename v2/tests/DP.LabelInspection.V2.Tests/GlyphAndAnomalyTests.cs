using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

public class GlyphAndAnomalyTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _dir;

    public GlyphAndAnomalyTests(ITestOutputHelper output)
    {
        _out = output;
        _dir = Path.Combine(Path.GetTempPath(), "dpli-glyph-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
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

    private static (GrayImage img, ImageRect text) TextLabel(string text, int seed = 7)
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, text, 60, 60, 5);
        LabelFactory.AddNoise(img, 4, seed);
        return (img, r);
    }

    private GlyphLibraryStore StoreWith(string capturedText, out int revision)
    {
        (GrayImage img, ImageRect r) = TextLabel(capturedText);
        List<ImageRect> lines = TextLineSplitter.Split(img, r.Inflate(12, 12), true);
        List<GlyphReference> glyphs = GlyphComparer.Capture(img, lines, capturedText, "test");
        var store = new GlyphLibraryStore(_dir);
        revision = store.Publish("font1", "测试字库", 0, glyphs).Revision;
        return store;
    }

    private static InspectionRecipe TextRecipe(ImageRect text, int revision, string? expected = null, bool recognize = true)
    {
        var recipe = new InspectionRecipe { Name = "g", ImageWidth = 600, ImageHeight = 200, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "t", Name = "字符", Kind = EZoneKind.Text, Rect = text.Inflate(12, 12) };
        zone.Options.GlyphLibraryId = "font1";
        zone.Options.GlyphLibraryRevision = revision;
        zone.Content.Expected = expected;
        if (!recognize)
        {
            zone.Tasks = EZoneTasks.Grade;
        }

        recipe.Zones.Add(zone);
        return recipe;
    }

    private async Task<ZoneResult> Run(GrayImage img, InspectionRecipe recipe, IGlyphLibraryProvider? store)
    {
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = new FontRecognizer(), GlyphLibraries = store };
        InspectionReport r = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult z = r.Zones.Single(z => z.ZoneId == "t" || z.ZoneId == "g");
        _out.WriteLine($"{z.Name} {z.Verdict} {z.Recognition?.Text} q={z.Quality?.Letter} limiting={z.Quality?.LimitingMetric}");
        foreach (QualityMetric m in z.Quality?.Metrics ?? new List<QualityMetric>())
        {
            _out.WriteLine($"  {m.Key,-20} {m.Value,8:F3} grade={m.Grade:F2} {m.Note}");
        }

        foreach (Finding f in z.Findings)
        {
            _out.WriteLine("  " + f);
        }

        return z;
    }

    [Fact]
    public async Task Glyph_compare_passes_on_good_print()
    {
        GlyphLibraryStore store = StoreWith("AB12345", out int rev);
        (GrayImage img, ImageRect r) = TextLabel("AB12345", seed: 99);
        ZoneResult z = await Run(img, TextRecipe(r, rev), store);
        Assert.Contains(z.Quality!.Metrics, m => m.Key == "glyph_difference" && m.Grade >= 3);
        Assert.Equal(EVerdict.Pass, z.Verdict);
    }

    [Fact]
    public async Task Glyph_compare_finds_partial_character()
    {
        GlyphLibraryStore store = StoreWith("AB12345", out int rev);
        (GrayImage img, ImageRect r) = TextLabel("AB12345", seed: 99);
        // 第 3 字“1”的竖笔中段擦掉一截（字符仍连通则 OCR 照样能读，但外观已坏）。
        int charW = 6 * 5;
        LabelFactory.FillRect(img, new ImageRect(r.X + 2 * charW + 10, r.Y + 12, 5, 12), 235);
        ZoneResult z = await Run(img, TextRecipe(r, rev, "AB12345", recognize: false), store);
        Assert.Contains(z.Findings, f => f.Code == "glyph_defect");
        Assert.Equal(EVerdict.Fail, z.Verdict);

        // 逐字结果指出是第 3 字，缺墨断开归为“断笔”。
        CharacterResult c = Assert.Single(z.Characters, c => c.Grade < 2.5);
        Assert.Equal("1", c.Char);
        Assert.Equal(ECharDefect.Broken, c.Defect);
        Assert.True(c.MissingInk > c.ExtraInk);
    }

    [Fact]
    public async Task Glyph_library_missing_character_fails()
    {
        GlyphLibraryStore store = StoreWith("AB123", out int rev);
        (GrayImage img, ImageRect r) = TextLabel("AB12345");
        ZoneResult z = await Run(img, TextRecipe(r, rev), store);
        Assert.Contains(z.Findings, f => f.Code == "glyph_reference_missing");
        Assert.Equal(EVerdict.Fail, z.Verdict);
    }

    [Fact]
    public async Task Glyph_library_not_loaded_is_error()
    {
        (GrayImage img, ImageRect r) = TextLabel("AB12345");
        ZoneResult z = await Run(img, TextRecipe(r, 1), null);
        Assert.Contains(z.Findings, f => f.Code == "glyph_library_missing");
        Assert.Equal(EVerdict.Error, z.Verdict);
    }

    [Fact]
    public void Glyph_library_revisions_are_immutable_and_stale_edits_rejected()
    {
        GlyphLibraryStore store = StoreWith("AB12345", out int rev1);
        GlyphLibrary lib1 = store.Get("font1", rev1)!;
        GlyphLibrary lib2 = store.Publish("font1", "测试字库", rev1, Array.Empty<GlyphReference>(), new[] { "A" });
        Assert.Equal(rev1 + 1, lib2.Revision);
        Assert.Null(lib2.Find("A"));
        Assert.NotNull(new GlyphLibraryStore(_dir).Get("font1", rev1)!.Find("A"));
        Assert.Equal(lib1.Glyphs.Count, lib2.Glyphs.Count + 1);
        Assert.Throws<InvalidOperationException>(() => store.Publish("font1", "测试字库", rev1, Array.Empty<GlyphReference>()));
    }

    [Fact]
    public void Recipe_validator_checks_glyph_binding()
    {
        var recipe = TextRecipe(new ImageRect(50, 50, 200, 50), 0);
        RecipeValidation v = RecipeValidator.Validate(recipe);
        Assert.Contains(v.Errors, e => e.Contains("版本"));
    }

    private static (GrayImage img, ImageRect logo) LogoLabel(int seed, int dx = 0, int dy = 0, byte bg = 235)
    {
        GrayImage img = LabelFactory.Blank(400, 300, bg);
        var logo = new ImageRect(120 + dx, 80 + dy, 140, 100);
        LabelFactory.FillRect(img, new ImageRect(logo.X + 10, logo.Y + 10, 120, 20), 30);
        LabelFactory.FillRect(img, new ImageRect(logo.X + 10, logo.Y + 40, 30, 50), 30);
        LabelFactory.FillRect(img, new ImageRect(logo.X + 60, logo.Y + 45, 70, 12), 120);
        BitmapFont.Draw(img, "PX", logo.X + 60, logo.Y + 62, 3);
        LabelFactory.AddNoise(img, 6, seed);
        return (img, logo);
    }

    private static AnomalyModel TrainLogo()
    {
        var samples = new List<(GrayImage, ImageRect)>();
        for (int i = 0; i < 4; i++)
        {
            (GrayImage img, ImageRect logo) = LogoLabel(10 + i, dx: i % 2, dy: i / 2);
            samples.Add((img, new ImageRect(120, 80, 140, 100).Inflate(6, 6)));
        }

        return AnomalyTrainer.Train(samples);
    }

    private static InspectionRecipe AnomalyRecipe(AnomalyModel model)
    {
        var recipe = new InspectionRecipe { Name = "a", ImageWidth = 400, ImageHeight = 300, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "g", Name = "Logo", Kind = EZoneKind.Graphic, Rect = new ImageRect(120, 80, 140, 100).Inflate(6, 6), Tasks = EZoneTasks.Grade };
        zone.Options.AnomalyModel = model;
        recipe.Zones.Add(zone);
        return recipe;
    }

    [Fact]
    public async Task Anomaly_model_passes_good_and_shifted_brighter_label()
    {
        AnomalyModel model = TrainLogo();
        (GrayImage img, _) = LogoLabel(77, dx: 3, dy: -2, bg: 245);
        ZoneResult z = await Run(img, AnomalyRecipe(model), null);
        Assert.Contains(z.Quality!.Metrics, m => m.Key == "anomaly_area" && m.Grade >= 3);
        Assert.DoesNotContain(z.Findings, f => f.Code == "anomaly");
    }

    [Fact]
    public async Task Anomaly_model_detects_missing_and_extra_ink()
    {
        AnomalyModel model = TrainLogo();
        (GrayImage img, ImageRect logo) = LogoLabel(78);
        LabelFactory.FillRect(img, new ImageRect(logo.X + 70, logo.Y + 12, 10, 14), 235);
        LabelFactory.FillRect(img, new ImageRect(logo.X + 100, logo.Y + 75, 6, 6), 40);
        ZoneResult z = await Run(img, AnomalyRecipe(model), null);
        Assert.True(z.Findings.Count(f => f.Code == "anomaly") >= 2);
        Assert.Equal(EVerdict.Fail, z.Verdict);
    }

    [Fact]
    public void Anomaly_training_needs_three_samples_and_roundtrips()
    {
        (GrayImage img, ImageRect logo) = LogoLabel(1);
        Assert.Throws<ArgumentException>(() => AnomalyTrainer.Train(new[] { (img, logo), (img, logo) }));
        AnomalyModel model = TrainLogo();
        InspectionRecipe recipe = AnomalyRecipe(model);
        string json = System.Text.Json.JsonSerializer.Serialize(recipe, JsonOptions.Default);
        InspectionRecipe back = System.Text.Json.JsonSerializer.Deserialize<InspectionRecipe>(json, JsonOptions.Default)!;
        Assert.True(back.Zones[0].Options.AnomalyModel!.IsValid);
        Assert.Equal(model.Mean, back.Zones[0].Options.AnomalyModel!.Mean);
    }
}
