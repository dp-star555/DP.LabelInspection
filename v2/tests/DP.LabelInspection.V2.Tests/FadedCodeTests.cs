using System;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

/// <summary>读不出的码（褪色成碎点）也必须按码分区并判 NG，不能在自动分区里变成“图形/文字”被放过。</summary>
public class FadedCodeTests
{
    /// <summary>把区域内的墨迹随机抹掉一部分（只保留 keep 比例），模拟碳带褪色/缺墨后的碎点状条码。</summary>
    private static void Fade(GrayImage img, ImageRect r, double keep, int seed = 5)
    {
        var rnd = new Random(seed);
        for (int y = r.Y; y < r.Bottom; y++)
        {
            for (int x = r.X; x < r.Right; x++)
            {
                if (img[x, y] < 128 && rnd.NextDouble() > keep)
                {
                    img[x, y] = 235;
                }
            }
        }
    }

    private static AutoZoningResult Zone(GrayImage img)
    {
        return new AutoZoner().Propose(img, Array.Empty<ImageRect>(), new AutoZoningOptions(), TestEngines.Create(), default);
    }

    [Fact]
    public async Task Faded_barcode_is_still_a_barcode_zone_and_fails()
    {
        GrayImage img = LabelFactory.Blank(900, 500);
        ImageRect bars = LabelFactory.DrawCode128(img, "FADED-123", 100, 100, 3, 120);
        BitmapFont.Draw(img, "LOT-2024", 100, 300, 4);
        Fade(img, bars, 0.3);

        AutoZoningResult z = Zone(img);
        Zone code = Assert.Single(z.Zones, q => q.Kind == EZoneKind.Barcode1D);
        Assert.True(code.Rect.Intersect(bars).Area > bars.Area * 0.8, $"{code.Rect} 应覆盖条码 {bars}");
        Assert.DoesNotContain(z.Zones, q => q.Kind == EZoneKind.Text && q.Rect.Intersect(bars).Area > 0);

        var recipe = new InspectionRecipe { Name = "faded", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Auto };
        InspectionReport rep = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
        Assert.Equal(EVerdict.Fail, rep.Zones.Single(q => q.Kind == EZoneKind.Barcode1D).Verdict);
    }

    [Fact]
    public void Faded_qr_is_recognized_by_finder_patterns()
    {
        GrayImage img = LabelFactory.Blank(600, 500);
        ImageRect qr = LabelFactory.DrawQr(img, "SN-0001-ABCDEFG", 150, 100, 8);
        Fade(img, qr, 0.45);
        Assert.Equal(EZoneKind.QrCode, MatrixStructure.Classify(img, qr));

        AutoZoningResult z = Zone(img);
        Assert.Contains(z.Zones, q => q.Kind == EZoneKind.QrCode && q.Rect.Intersect(qr).Area > qr.Area * 0.8);
    }

    [Fact]
    public void Data_matrix_structure_is_recognized_without_decoding()
    {
        GrayImage img = LabelFactory.Blank(400, 400);
        ImageRect dm = LabelFactory.DrawDataMatrix(img, "DM-STRUCT-01", 100, 100, 8);
        Assert.Equal(EZoneKind.DataMatrix, MatrixStructure.Classify(img, dm));
    }

    [Fact]
    public void Text_blocks_are_not_stripes_or_matrix_codes()
    {
        GrayImage img = LabelFactory.Blank(900, 600);
        ImageRect block = BitmapFont.Draw(img, "PN AB12345", 60, 60, 6);
        for (int i = 1; i < 5; i++)
        {
            block = block.Union(BitmapFont.Draw(img, "LOT-2024 0011", 60, 60 + i * 60, 6));
        }

        Assert.Empty(StripeRegionFinder.Find(img, img.Bounds));
        Assert.Null(MatrixStructure.Classify(img, block));
    }

    [Fact]
    public void Clean_barcode_found_by_stripes_and_qr_row_is_not_a_stripe()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var found = StripeRegionFinder.Find(img, img.Bounds);
        ImageRect bar = Assert.Single(found);
        Assert.True(bar.Intersect(l.Barcode).Area > l.Barcode.Area * 0.8, $"{bar} vs {l.Barcode}");
    }

    [Fact]
    public void Adjacent_barcodes_are_not_merged()
    {
        GrayImage img = LabelFactory.Blank(1100, 300);
        ImageRect a = LabelFactory.DrawCode128(img, "LEFT01", 40, 80, 2, 80);
        ImageRect b = LabelFactory.DrawCode128(img, "RIGHT2", a.Right + 24, 80, 2, 80);
        AutoZoningResult z = Zone(img);
        var codes = z.Zones.Where(q => q.Kind == EZoneKind.Barcode1D).OrderBy(q => q.Rect.X).ToList();
        Assert.Equal(2, codes.Count);
        Assert.True(codes[0].Rect.Right <= b.X, $"左码 {codes[0].Rect} 不应伸进右码 {b}");
        Assert.True(codes[1].Rect.X <= b.X + 1, $"右码 {codes[1].Rect} 应从 {b.X} 开始");
    }

    [Fact]
    public async Task White_line_across_barcode_is_a_line_defect()
    {
        GrayImage img = LabelFactory.Blank(900, 400);
        ImageRect bars = LabelFactory.DrawCode128(img, "LINE-0001", 100, 100, 3, 120);
        var recipe = new InspectionRecipe { Name = "line", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Auto };
        var inspector = new LabelInspector(TestEngines.Create());

        InspectionReport ok = await inspector.InspectAsync(new InspectionRequest(img, recipe));
        Assert.DoesNotContain(ok.Zones.SelectMany(z => z.Findings), f => f.Code == "barcode_line_defect");

        // 打印头坏点：一条 3px 白线横穿条码。两段各自仍能读出相同内容，应并回一个码区并报断线。
        LabelFactory.FillRect(img, new ImageRect(bars.X, bars.Y + 55, bars.Width, 3), 235);
        InspectionReport ng = await inspector.InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult code = Assert.Single(ng.Zones, z => z.Kind == EZoneKind.Barcode1D);
        Finding line = Assert.Single(code.Findings, f => f.Code == "barcode_line_defect");
        Assert.True(line.Rect!.Value.Y <= bars.Y + 56 && line.Rect.Value.Bottom >= bars.Y + 57, $"{line.Rect}");
        Assert.Equal(EVerdict.Fail, code.Verdict);
    }

    [Fact]
    public void Isolated_spot_in_blank_area_is_stray_ink_but_colon_column_is_not()
    {
        GrayImage img = LabelFactory.Blank(1200, 700, 150);
        BitmapFont.Draw(img, "PN", 60, 100, 5, 30);
        BitmapFont.Draw(img, "AB12345", 400, 100, 5, 30);
        // 与两侧文字都隔开一段的冒号（版式上的对齐列）。
        LabelFactory.FillRect(img, new ImageRect(250, 108, 6, 6), 30);
        LabelFactory.FillRect(img, new ImageRect(250, 124, 6, 6), 30);
        // 大片空白里的孤立墨点。
        for (int y = 0; y < 14; y++)
        {
            for (int x = 0; x < 14; x++)
            {
                if ((x - 7) * (x - 7) + (y - 7) * (y - 7) <= 49)
                {
                    img[800 + x, 450 + y] = 30;
                }
            }
        }

        AutoZoningResult z = Zone(img);
        Finding stray = Assert.Single(z.Findings, f => f.Code == "stray_ink");
        Assert.True(stray.Rect!.Value.X >= 790, $"{stray.Rect}");
    }
}
