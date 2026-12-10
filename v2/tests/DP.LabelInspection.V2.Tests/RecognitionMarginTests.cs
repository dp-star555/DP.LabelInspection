using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Node;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zoning;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

/// <summary>从多个角度看识别：读出来稳不稳（识别余量）、两种识别方法是否一致（交叉验证）、字离被认错还有多远（易混余量）。</summary>
public class RecognitionMarginTests
{
    private readonly ITestOutputHelper _out;

    public RecognitionMarginTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private async Task<(InspectionReport Report, ZoneResult Zone)> Run(GrayImage img, Zone zone, InspectionEngines engines, bool margin = true)
    {
        var recipe = new InspectionRecipe { Name = "m", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        recipe.Policy.MeasureRecognitionMargin = margin;
        recipe.Zones.Add(zone);
        InspectionReport report = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult z = report.Zones.Single();
        _out.WriteLine($"{z.ReadStatus}/{z.ReadVerdict} quality={z.Quality?.Letter}/{z.QualityVerdict} margin={z.Recognition?.Margin} {z.Recognition?.MarginNote} cross={z.Recognition?.CrossCheck}");
        foreach (Finding f in z.Findings)
        {
            _out.WriteLine($"  [{f.Aspect}] {f}");
        }

        return (report, z);
    }

    private static Zone Qr(ImageRect r)
    {
        return new Zone { Id = "qr", Name = "二维码", Kind = EZoneKind.QrCode, Rect = r.Inflate(20, 20) };
    }

    [Fact]
    public async Task Well_printed_code_has_full_margin_and_no_finding()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 80, 80, module: 6);
        (InspectionReport report, ZoneResult z) = await Run(img, Qr(r), TestEngines.Create());
        Assert.Equal(EReadStatus.Read, z.ReadStatus);
        Assert.True(z.Recognition!.Margin >= 3, z.Recognition.MarginNote);
        Assert.DoesNotContain(z.Findings, f => f.Code == "recognition_margin_low");
        Assert.Equal(z.Recognition.Margin, LabelNodeOutputs.From(report, "", null).ReadMargin);
    }

    [Fact]
    public async Task Barely_readable_code_reads_ok_but_low_margin_is_a_recognition_review()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        // 很淡、模块只有 2px：原图读得出，稍一变差就读不出。
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 100, 100, module: 2, ink: 175);
        (_, ZoneResult z) = await Run(img, Qr(r), TestEngines.Create());
        // 内容读对了，但余量不足：识别状态是“可读·不稳”，识别方面复核。
        Assert.Equal(EReadStatus.Uncertain, z.ReadStatus);
        Assert.Equal("SN-0001-ABC", z.Recognition!.Text);
        Assert.True(z.Recognition!.Margin <= 1, z.Recognition.MarginNote);
        Finding f = Assert.Single(z.Findings, f => f.Code == "recognition_margin_low");
        Assert.Equal(EFindingAspect.Recognition, f.Aspect);
        Assert.Equal(EVerdict.Review, f.Verdict);
    }

    [Fact]
    public async Task Margin_tells_which_direction_hurts_small_modules_fear_blur_faded_print_fears_contrast()
    {
        GrayImage small = LabelFactory.Blank(300, 300);
        ImageRect rs = LabelFactory.DrawQr(small, "SN-0001-ABC", 100, 100, module: 2);
        (_, ZoneResult zs) = await Run(small, Qr(rs), TestEngines.Create());
        Assert.True(zs.Recognition!.MarginLevels!["blur"] < zs.Recognition.MarginLevels["contrast"], zs.Recognition.MarginNote);
        Assert.Contains("最怕模糊", zs.Recognition.MarginNote);

        GrayImage faded = LabelFactory.Blank(300, 300);
        ImageRect rf = LabelFactory.DrawQr(faded, "SN-0001-ABC", 80, 80, module: 6, ink: 165);
        (_, ZoneResult zf) = await Run(faded, Qr(rf), TestEngines.Create());
        Assert.True(zf.Recognition!.MarginLevels!["contrast"] < zf.Recognition.MarginLevels["blur"], zf.Recognition.MarginNote);
    }

    [Fact]
    public async Task Margin_is_not_measured_unless_the_policy_asks()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 80, 80, module: 6);
        (InspectionReport report, ZoneResult z) = await Run(img, Qr(r), TestEngines.Create(), margin: false);
        Assert.Null(z.Recognition!.Margin);
        Assert.Null(LabelNodeOutputs.From(report, "", null).ReadMargin);
    }

    [Fact]
    public async Task Text_margin_is_measured_with_the_text_recognizer()
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, "AB12345", 60, 60, 5);
        var zone = new Zone { Id = "t", Name = "字符", Kind = EZoneKind.Text, Rect = r.Inflate(12, 12) };
        (_, ZoneResult z) = await Run(img, zone, TestEngines.Create(new FontRecognizer()));
        Assert.Equal("AB12345", z.Recognition!.Text);
        Assert.NotNull(z.Recognition.Margin);
    }

    [Fact]
    public async Task Barcode_under_strong_lighting_gradient_is_read_after_flattening()
    {
        GrayImage img = LabelFactory.Blank(420, 160);
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345678", 40, 35, module: 3);
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                img[x, y] = (byte)(img[x, y] * (1 - 0.55 * x / (img.Width - 1.0)));
            }
        }

        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = r.Inflate(20, 8).ClampTo(img.Width, img.Height) };
        (_, ZoneResult z) = await Run(img, zone, TestEngines.Create(), margin: false);
        Assert.Equal("AB12345678", z.Recognition?.Text);

        // 照明不均是成像问题：按拉平后的图评级，印刷本身没问题就不判质量 NG，另报成像复核。
        Assert.True(z.Quality!.Grade >= 2.5, $"{z.Quality.Letter} {z.Quality.LimitingMetric}");
        Assert.NotEqual(EVerdict.Fail, z.QualityVerdict);
        Finding f = Assert.Single(z.Findings, f => f.Code == "image_uneven_light");
        Assert.Equal(EFindingAspect.Imaging, f.Aspect);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Barcode_unreadable_because_bars_thinned_or_spread_is_blamed_on_print(int grow)
    {
        GrayImage img = LabelFactory.Blank(420, 160);
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345678", 40, 35, module: 3);
        // 每条两边各收缩/扩张 1px：模块 3px 时窄条只剩 1px 或窄空只剩 1px。
        for (int pass = 0; pass < 1; pass++)
        {
            GrayImage src = img.Clone();
            for (int y = r.Y; y < r.Bottom; y++)
            {
                for (int x = r.X - 2; x < r.Right + 2; x++)
                {
                    byte a = src[x - 1, y], b = src[x, y], c = src[x + 1, y];
                    img[x, y] = grow < 0 ? Math.Max(a, Math.Max(b, c)) : Math.Min(a, Math.Min(b, c));
                }
            }
        }

        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = r.Inflate(20, 8).ClampTo(img.Width, img.Height) };
        (_, ZoneResult z) = await Run(img, zone, TestEngines.Create(), margin: false);
        _out.WriteLine(z.Summary);
        if (z.ReadStatus == EReadStatus.Unreadable)
        {
            Finding f = Assert.Single(z.Findings, f => f.Code == "quality_below_min");
            Assert.Equal(EFindingAspect.PrintQuality, f.Aspect);
            Assert.Contains(grow < 0 ? "变窄" : "变宽", f.Message);
            Assert.DoesNotContain("多半不是", f.Message);
        }

        QualityMetric growth = Assert.Single(z.Quality!.Metrics, m => m.Key == "print_growth");
        Assert.True(grow < 0 ? growth.Value < -0.25 : growth.Value > 0.25, $"growth {growth.Value}");
    }

    [Fact]
    public async Task Evenly_lit_code_is_not_reported_as_uneven_light()
    {
        GrayImage img = LabelFactory.Blank(420, 160);
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345678", 40, 35, module: 3);
        // 码旁边有一大块深色（标签外背景/色块），不是照明不均。
        LabelFactory.FillRect(img, new ImageRect(0, 0, 30, 160), 40);
        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = r.Inflate(20, 8).ClampTo(img.Width, img.Height) };
        (_, ZoneResult z) = await Run(img, zone, TestEngines.Create(), margin: false);
        Assert.DoesNotContain(z.Findings, f => f.Code == "image_uneven_light");
    }

    private static (GrayImage Img, ImageRect Text, InMemoryLibraries Libs) TextWithLibrary(string text)
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, text, 60, 60, 5);
        LabelFactory.AddNoise(img, 4, 7);
        List<ImageRect> lines = TextLineSplitter.Split(img, r.Inflate(12, 12), true);
        var lib = new GlyphLibrary { Id = "lib", Name = "测试", Revision = 1, Glyphs = GlyphComparer.Capture(img, lines, text, "test") };
        return (img, r, new InMemoryLibraries(lib));
    }

    private static Zone TextZone(ImageRect r)
    {
        var zone = new Zone { Id = "t", Name = "字符", Kind = EZoneKind.Text, Rect = r.Inflate(12, 12) };
        zone.Options.GlyphLibraryId = "lib";
        zone.Options.GlyphLibraryRevision = 1;
        return zone;
    }

    [Fact]
    public async Task Template_cross_check_agrees_with_a_correct_reading()
    {
        (GrayImage img, ImageRect r, InMemoryLibraries libs) = TextWithLibrary("8B0D1");
        var engines = new InspectionEngines { TextRecognizer = new FontRecognizer(), GlyphLibraries = libs };
        (_, ZoneResult z) = await Run(img, TextZone(r), engines, margin: false);
        Assert.Contains("一致", z.Recognition!.CrossCheck);
        Assert.DoesNotContain("不一致", z.Recognition.CrossCheck);
        Assert.DoesNotContain(z.Findings, f => f.Code == "recognition_disagreement");
        Assert.All(z.Characters, c => Assert.Equal(c.Char, c.TemplateChar));
        Assert.All(z.Characters, c => Assert.True(c.ConfusionGap > 0, $"{c.Char} gap {c.ConfusionGap} vs {c.ConfusableWith}"));
    }

    [Fact]
    public async Task Template_cross_check_flags_a_misread_character_for_review()
    {
        (GrayImage img, ImageRect r, InMemoryLibraries libs) = TextWithLibrary("8B0D1");
        // 识别引擎把 “8” 读成 “B”：模板法独立地认出它更像 “8”。
        var engines = new InspectionEngines { TextRecognizer = new Substitute(new FontRecognizer(), '8', 'B'), GlyphLibraries = libs };
        (_, ZoneResult z) = await Run(img, TextZone(r), engines, margin: false);
        Finding f = Assert.Single(z.Findings, f => f.Code == "recognition_disagreement");
        Assert.Equal(EFindingAspect.Recognition, f.Aspect);
        Assert.Contains("“8”", f.Message);
        Assert.Contains("不一致", z.Recognition!.CrossCheck);
    }

    private sealed class InMemoryLibraries : IGlyphLibraryProvider
    {
        private readonly GlyphLibrary _lib;

        public InMemoryLibraries(GlyphLibrary lib)
        {
            _lib = lib;
        }

        public GlyphLibrary? Get(string id, int revision)
        {
            return id == _lib.Id ? _lib : null;
        }
    }

    private sealed class Substitute : ITextRecognizer
    {
        private readonly ITextRecognizer _inner;
        private readonly char _from;
        private readonly char _to;

        public Substitute(ITextRecognizer inner, char from, char to)
        {
            _inner = inner;
            _from = from;
            _to = to;
        }

        public string Name
        {
            get { return "subst"; }
        }

        public TextRecognition Recognize(GrayImage line, CancellationToken cancellationToken)
        {
            TextRecognition r = _inner.Recognize(line, cancellationToken);
            r.Text = r.Text.Replace(_from, _to);
            return r;
        }
    }
}
