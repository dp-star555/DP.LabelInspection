using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Node;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

/// <summary>识别与印刷质量是两条独立的轴：质量差可能仍读得出，读不出也可能印得不差。</summary>
public class ReadVsQualityTests
{
    private readonly ITestOutputHelper _out;

    public ReadVsQualityTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private async Task<(InspectionReport Report, ZoneResult Zone)> Run(GrayImage img, Zone zone, InspectionEngines engines, InspectionPolicy? policy = null)
    {
        var recipe = new InspectionRecipe { Name = "rq", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        if (policy != null)
        {
            recipe.Policy = policy;
        }

        recipe.Zones.Add(zone);
        InspectionReport report = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult z = report.Zones.Single(x => x.ZoneId == zone.Id);
        _out.WriteLine($"verdict={z.Verdict} read={z.ReadStatus}/{z.ReadVerdict} quality={z.Quality?.Letter}/{z.QualityVerdict} imaging={z.ImagingVerdict} :: {z.Summary}");
        foreach (Finding f in z.Findings)
        {
            _out.WriteLine($"  [{f.Aspect}] {f}");
        }

        return (report, z);
    }

    private static Zone QrZone(ImageRect r)
    {
        return new Zone { Id = "qr", Name = "二维码", Kind = EZoneKind.QrCode, Rect = r.Inflate(20, 20) };
    }

    [Fact]
    public async Task Faded_but_readable_code_is_read_ok_and_quality_fail()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 80, 80, module: 6, ink: 160);
        (InspectionReport report, ZoneResult z) = await Run(img, QrZone(r), TestEngines.Create());
        Assert.Equal(EReadStatus.Read, z.ReadStatus);
        Assert.Equal(EVerdict.Pass, z.ReadVerdict);
        Assert.Equal(EVerdict.Fail, z.QualityVerdict);
        Assert.Equal(EVerdict.Fail, z.Verdict);
        Assert.Contains("可识别", z.Summary);
        Assert.Contains(z.Findings, f => f.Code == "quality_below_min" && f.Message.StartsWith("可识别"));
        Assert.Equal(EVerdict.Pass, report.ReadVerdict);
        Assert.Equal(EVerdict.Fail, report.QualityVerdict);

        LabelNodeOutputs outputs = LabelNodeOutputs.From(report, "", null);
        Assert.Equal(EVerdict.Pass, outputs.Get(NodePorts.ReadVerdict));
        Assert.Equal(EVerdict.Fail, outputs.Get(NodePorts.QualityVerdict));
    }

    [Fact]
    public async Task Policy_can_downgrade_readable_poor_quality_to_review()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 80, 80, module: 6, ink: 160);
        (_, ZoneResult z) = await Run(img, QrZone(r), TestEngines.Create(), new InspectionPolicy { QualityBelowMinWhenReadable = EVerdict.Review });
        Assert.Equal(EVerdict.Review, z.Verdict);
        Assert.Equal(EVerdict.Review, z.QualityVerdict);
        Assert.Equal(EReadStatus.Read, z.ReadStatus);
    }

    [Fact]
    public async Task Wrong_content_is_a_read_problem_not_a_quality_problem()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABC", 80, 80, module: 6);
        Zone zone = QrZone(r);
        zone.Content.Expected = "SN-0002-ABC";
        (InspectionReport report, ZoneResult z) = await Run(img, zone, TestEngines.Create());
        Assert.Equal(EReadStatus.Mismatch, z.ReadStatus);
        Assert.Equal(EVerdict.Fail, z.ReadVerdict);
        Assert.Equal(EVerdict.Pass, z.QualityVerdict);
        Assert.Equal(EGrade.A, z.Quality!.Letter);
    }

    [Fact]
    public async Task Low_ocr_confidence_does_not_lower_print_grade()
    {
        GrayImage img = LabelFactory.Blank(500, 120);
        ImageRect r = BitmapFont.Draw(img, "AB12345", 30, 30, 6);
        var zone = new Zone { Id = "t", Name = "文字", Kind = EZoneKind.Text, Rect = r.Inflate(10, 10) };
        (_, ZoneResult sure) = await Run(img, zone, TestEngines.Create());
        (_, ZoneResult unsure) = await Run(img, zone, TestEngines.Create(new ScaledConfidence(new FontRecognizer(), 0.3)));
        Assert.Equal(EReadStatus.Read, sure.ReadStatus);
        Assert.Equal(EReadStatus.Uncertain, unsure.ReadStatus);
        Assert.Equal(sure.Quality!.Grade, unsure.Quality!.Grade, 3);
        Assert.True(unsure.Quality.Metrics.Single(m => m.Key == "ocr_confidence").Informational);
        Assert.Contains(unsure.Findings, f => f.Code == "text_low_confidence" && f.Aspect == EFindingAspect.Recognition);
        Assert.Equal(EVerdict.Pass, unsure.QualityVerdict);
        Assert.All(unsure.Characters, c => Assert.NotNull(c.ReadGrade));
        Assert.All(unsure.Characters, c => Assert.NotEqual(ECharDefect.LowConfidence, c.Defect));
    }

    [Fact]
    public async Task Unreadable_text_with_good_print_is_reported_as_read_problem()
    {
        GrayImage img = LabelFactory.Blank(500, 120);
        ImageRect r = BitmapFont.Draw(img, "AB12345", 30, 30, 6);
        var zone = new Zone { Id = "t", Name = "文字", Kind = EZoneKind.Text, Rect = r.Inflate(10, 10) };
        (InspectionReport report, ZoneResult z) = await Run(img, zone, TestEngines.Create(new BlindRecognizer()));
        Assert.Equal(EReadStatus.Unreadable, z.ReadStatus);
        Assert.Equal(EVerdict.Fail, z.ReadVerdict);
        Assert.Equal(EVerdict.Pass, z.QualityVerdict);
        Assert.StartsWith("读不出", z.Summary);
        Assert.Equal(EVerdict.Fail, report.ReadVerdict);
        Assert.Equal(EVerdict.Pass, report.QualityVerdict);
    }

    [Fact]
    public void Finding_aspects_cover_imaging_codes()
    {
        Assert.Equal(EFindingAspect.Imaging, FindingAspects.Of("image_noisy"));
        Assert.Equal(EFindingAspect.Imaging, FindingAspects.Of("code_perspective"));
        Assert.Equal(EFindingAspect.Recognition, FindingAspects.Of("code_unreadable"));
        Assert.Equal(EFindingAspect.Content, FindingAspects.Of("content_mismatch"));
        Assert.Equal(EFindingAspect.PrintQuality, FindingAspects.Of("barcode_compressed"));
    }

    private sealed class ScaledConfidence : ITextRecognizer
    {
        private readonly ITextRecognizer _inner;
        private readonly double _factor;

        public ScaledConfidence(ITextRecognizer inner, double factor)
        {
            _inner = inner;
            _factor = factor;
        }

        public string Name
        {
            get { return "scaled"; }
        }

        public TextRecognition Recognize(GrayImage line, CancellationToken cancellationToken)
        {
            TextRecognition r = _inner.Recognize(line, cancellationToken);
            r.Confidence *= _factor;
            r.CharConfidences = r.CharConfidences.Select(c => c * _factor).ToList();
            return r;
        }
    }

    private sealed class BlindRecognizer : ITextRecognizer
    {
        public string Name
        {
            get { return "blind"; }
        }

        public TextRecognition Recognize(GrayImage line, CancellationToken cancellationToken)
        {
            return new TextRecognition();
        }
    }
}
