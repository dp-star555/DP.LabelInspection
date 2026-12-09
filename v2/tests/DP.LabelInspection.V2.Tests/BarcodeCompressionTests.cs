using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;
using ZXing;
using ZXing.Common;

namespace DP.LabelInspection.V2.Tests;

/// <summary>一维码横向压缩 / 密度过高。</summary>
public class BarcodeCompressionTests
{
    private readonly ITestOutputHelper _out;

    public BarcodeCompressionTests(ITestOutputHelper output)
    {
        _out = output;
    }

    /// <summary>按非整数模块宽画 Code128（像素按覆盖率灰度过渡），模拟走纸打滑、步进不准造成的横向压缩。</summary>
    private static ImageRect DrawScaled(GrayImage img, string text, int x, int y, double module, int height = 90, byte ink = 25, byte bg = 235)
    {
        BitMatrix m = new MultiFormatWriter().encode(text, BarcodeFormat.CODE_128, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });
        int widthPx = (int)Math.Ceiling(m.Width * module);
        for (int px = 0; px < widthPx; px++)
        {
            double a = px / module;
            double b = (px + 1) / module;
            double cover = 0;
            for (int c = (int)Math.Floor(a); c < Math.Min(m.Width, (int)Math.Ceiling(b)); c++)
            {
                if (m[c, 0])
                {
                    cover += Math.Min(b, c + 1) - Math.Max(a, c);
                }
            }

            cover = Math.Clamp(cover / (b - a), 0, 1);
            byte v = (byte)Math.Round(bg - cover * (bg - ink));
            for (int dy = 0; dy < height; dy++)
            {
                img[x + px, y + dy] = v;
            }
        }

        return new ImageRect(x, y, widthPx, height);
    }

    private QualityResult Grade(double module, double? reference, List<Finding> findings, int height = 90)
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = DrawScaled(img, "AB12345678", 100, 100, module, height);
        QualityResult q = new LinearBarcodeGrader { ReferenceAspect = reference }.Grade(img, r.Inflate(4, 4), true, EBarcodeSymbology.Code128, true, findings);
        foreach (QualityMetric m in q.Metrics.Where(m => m.Key is "symbol_aspect" or "width_deviation" or "narrow_element" or "x_dimension"))
        {
            _out.WriteLine($"module={module} {m.Key}={m.Value:F4} grade={m.Grade:F2} {m.Note}");
        }

        return q;
    }

    [Fact]
    public void Aspect_is_independent_of_camera_distance()
    {
        // 同一张码离相机远近不同：宽和高同比例缩放，宽高比不变。
        double near = Grade(3, null, new()).Metrics.Single(m => m.Key == "symbol_aspect").Value;
        double far = Grade(2, null, new(), height: 60).Metrics.Single(m => m.Key == "symbol_aspect").Value;
        Assert.InRange(far / near, 0.98, 1.02);
    }

    [Fact]
    public void Illumination_ramp_does_not_change_measured_width()
    {
        // 光照从左到右降到一半：全局阈值会把偏暗一侧的静区算进条码，宽度变大被误报“拉伸”。
        double reference = Grade(3, null, new()).Metrics.Single(m => m.Key == "symbol_aspect").Value;
        GrayImage img = LabelFactory.Blank();
        ImageRect r = DrawScaled(img, "AB12345678", 100, 100, 3, 90);
        ImageRect zone = r.Inflate(40, 4);
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                double t = Math.Clamp((x - zone.X) / (double)zone.Width, 0, 1);
                img[x, y] = (byte)(img[x, y] * (1 - 0.55 * t));
            }
        }

        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader { ReferenceAspect = reference }.Grade(img, zone, true, EBarcodeSymbology.Code128, true, findings);
        QualityMetric dev = q.Metrics.Single(m => m.Key == "width_deviation");
        _out.WriteLine($"{dev.Value:F4} {dev.Note}");
        Assert.True(dev.Value < 0.02);
        Assert.DoesNotContain(findings, f => f.Code is "barcode_compressed" or "barcode_stretched");
    }

    [Fact]
    public void Compressed_barcode_is_reported_against_reference_aspect()
    {
        double reference = Grade(3, null, new()).Metrics.Single(m => m.Key == "symbol_aspect").Value;

        var ok = new List<Finding>();
        QualityResult good = Grade(3, reference, ok);
        Assert.True(good.Metrics.Single(m => m.Key == "width_deviation").Grade >= 3.5);
        Assert.DoesNotContain(ok, f => f.Code == "barcode_compressed");

        var bad = new List<Finding>();
        QualityResult squeezed = Grade(3 * 0.88, reference, bad);
        QualityMetric dev = squeezed.Metrics.Single(m => m.Key == "width_deviation");
        Assert.InRange(dev.Value, 0.10, 0.14);
        Assert.Contains(bad, f => f.Code == "barcode_compressed");
        Assert.True(squeezed.Grade <= dev.Grade + 1e-9);
    }

    [Fact]
    public async Task Unreadable_dense_barcode_explains_the_cause()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = DrawScaled(img, "AB12345678", 100, 100, 0.8);
        var recipe = new InspectionRecipe { Name = "b", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        recipe.Zones.Add(new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = r.Inflate(20, 10) });
        InspectionReport report = await new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() }).InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult z = report.Zones.Single(z => z.ZoneId == "b");
        foreach (Finding f in z.Findings)
        {
            _out.WriteLine(f.ToString());
        }

        Finding unreadable = Assert.Single(z.Findings, f => f.Code == "code_unreadable");
        Assert.Contains("可能原因", unreadable.Message);
    }
}
