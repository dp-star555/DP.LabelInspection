using System.Linq;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

public class AutoZoningTests
{
    private readonly ITestOutputHelper _out;

    public AutoZoningTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private AutoZoningResult Run(GrayImage img, params ImageRect[] exclusions)
    {
        AutoZoningResult r = new AutoZoner().Propose(img, exclusions, new AutoZoningOptions(), TestEngines.Create(), default);
        foreach (Zone z in r.Zones)
        {
            _out.WriteLine($"{z.Id} {z.Kind} {z.Rect}");
        }

        foreach (var f in r.Findings)
        {
            _out.WriteLine(f.ToString() + " " + f.Rect);
        }

        foreach (var l in r.HumanReadableLinks)
        {
            _out.WriteLine($"HRI {l.TextZoneId} -> {l.CodeZoneId}");
        }

        return r;
    }

    [Fact]
    public void Finds_codes_text_and_links_hri()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        AutoZoningResult r = Run(img);
        Zone bar = Assert.Single(r.Zones, z => z.Kind == EZoneKind.Barcode1D);
        Assert.True(bar.Rect.Contains(l.Barcode.Inflate(-1, -1)), $"barcode {bar.Rect} should cover {l.Barcode}");
        Assert.True(bar.Rect.Bottom < l.Hri.Y, "人读文字不应并入条码区");
        Assert.Single(r.Zones, z => z.Kind == EZoneKind.QrCode && z.Rect.IoU(l.Qr) > 0.6);
        Assert.Equal(3, r.Zones.Count(z => z.Kind == EZoneKind.Text));
        Assert.True(r.Readings.ContainsKey(bar.Id));
        (string textId, string codeId) = Assert.Single(r.HumanReadableLinks);
        Assert.Equal(bar.Id, codeId);
        Assert.True(r.Zones.Single(z => z.Id == textId).Rect.Contains(l.Hri));
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void Undecodable_barcode_still_found_by_bar_structure()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect b = LabelFactory.DrawCode128(img, "AB12345", 60, 60);
        // 大面积擦除中段使其无法译码
        LabelFactory.FillRect(img, new ImageRect(b.X + b.Width / 3, b.Y, b.Width / 4, b.Height), 235);
        AutoZoningResult r = Run(img);
        Assert.Contains(r.Zones, z => z.Kind == EZoneKind.Barcode1D);
        Assert.Empty(r.Readings);
    }

    [Fact]
    public void Stray_ink_reported()
    {
        (GrayImage img, _) = LabelFactory.Standard();
        LabelFactory.FillRect(img, new ImageRect(450, 500, 7, 7), 30);
        AutoZoningResult r = Run(img);
        Assert.Contains(r.Findings, f => f.Code == "stray_ink");
    }

    [Fact]
    public void Exclusions_are_respected()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        AutoZoningResult r = Run(img, l.Qr.Inflate(10, 10), l.Line2.Inflate(5, 5));
        Assert.DoesNotContain(r.Zones, z => z.Kind == EZoneKind.QrCode);
        Assert.Equal(2, r.Zones.Count(z => z.Kind == EZoneKind.Text));
    }

    [Fact]
    public void Graphic_block_classified_as_graphic()
    {
        GrayImage img = LabelFactory.Blank();
        BitmapFont.Draw(img, "PN 123", 60, 60, 4);
        LabelFactory.FillRect(img, new ImageRect(400, 200, 120, 120), 30);
        LabelFactory.FillRect(img, new ImageRect(430, 230, 60, 60), 235);
        AutoZoningResult r = Run(img);
        Assert.Contains(r.Zones, z => z.Kind == EZoneKind.Graphic && z.Rect.Contains(new ImageRect(400, 200, 120, 120)));
    }
}
