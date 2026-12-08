using System;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

/// <summary>
/// 极限成像工况（tools/DP.LabelInspection.V2.Bench 的完整矩阵的精简回归）：
/// 任意 90° 倍数旋转、小角度倾斜、强噪声、淡墨、局部反光。要求读码与分区不变，成像问题不判成印刷不良。
/// </summary>
public class ExtremeConditionTests
{
    private const string BarText = "AB12345";

    private static GrayImage OnBackground(GrayImage lab, int seed = 3)
    {
        var img = new GrayImage(lab.Width + 300, lab.Height + 240);
        var rnd = new Random(seed);
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            img.Pixels[i] = (byte)rnd.Next(120, 200);
        }

        for (int y = 0; y < lab.Height; y++)
        {
            for (int x = 0; x < lab.Width; x++)
            {
                img[150 + x, 120 + y] = lab[x, y];
            }
        }

        return img;
    }

    private static Task<InspectionReport> Inspect(LabelInspector inspector, GrayImage img)
    {
        var recipe = new InspectionRecipe { Name = "extreme", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Auto };
        return inspector.InspectAsync(new InspectionRequest(img, recipe));
    }

    private static string? Bar(InspectionReport r)
    {
        return r.Zones.FirstOrDefault(z => z.Kind == EZoneKind.Barcode1D)?.Recognition?.Text;
    }

    private static int Texts(InspectionReport r)
    {
        return r.Zones.Count(z => z.Kind == EZoneKind.Text);
    }

    [Theory]
    [InlineData(1, 270)]
    [InlineData(2, 180)]
    [InlineData(3, 90)]
    public async Task Label_in_any_quarter_orientation_is_turned_upright(int clockwiseTurns, int expectedCorrection)
    {
        GrayImage upright = OnBackground(LabelFactory.Standard().img);
        GrayImage turned = ImageOps.RotateQuarter(upright, clockwiseTurns);
        var inspector = new LabelInspector(TestEngines.Create());
        InspectionReport a = await Inspect(inspector, upright);
        InspectionReport b = await Inspect(inspector, turned);

        Assert.Equal(0, a.Rotation);
        Assert.Equal(expectedCorrection, b.Rotation);
        Assert.Equal(BarText, Bar(b));
        Assert.Equal(Texts(a), Texts(b));
        Assert.DoesNotContain(b.Zones, z => z.Verdict == EVerdict.Fail);
        Assert.All(b.Zones, z => Assert.True(turned.Bounds.Contains(z.Rect), $"{z.Rect} 超出图像"));

        // 同一现场方向固定：第二张同方向的图直接按记住的方向检测，不再倒置重检。
        InspectionReport c = await Inspect(inspector, turned);
        Assert.Equal(expectedCorrection, c.Rotation);
        Assert.DoesNotContain(c.Timings.Keys, k => k.Contains("倒置重检"));
    }

    [Fact]
    public async Task Tilted_label_is_deskewed_and_codes_still_read()
    {
        GrayImage img = OnBackground(LabelFactory.Standard().img);
        // Deskew(img, −5)：输出中的水平线对应原图 −5°，即把内容转了 +5°。
        GrayImage tilted = ImageOps.Deskew(img, -5);
        InspectionReport r = await Inspect(new LabelInspector(TestEngines.Create()), tilted);

        Assert.InRange(r.Skew, 4.5, 5.5);
        Assert.Equal(BarText, Bar(r));
        Assert.Contains(r.Zones, z => z.Kind == EZoneKind.QrCode && z.Recognition?.Text == "SN-0001");
        Assert.Contains("几何/倾斜估计", r.Timings.Keys);
    }

    [Fact]
    public async Task Heavy_noise_is_reported_as_imaging_problem_not_print_failure()
    {
        var inspector = new LabelInspector(TestEngines.Create());
        GrayImage clean = OnBackground(LabelFactory.Standard().img);
        GrayImage noisy = OnBackground(LabelFactory.Standard().img);
        LabelFactory.AddNoise(noisy, 60);
        InspectionReport a = await Inspect(inspector, clean);
        InspectionReport b = await Inspect(inspector, noisy);

        Assert.Equal(Texts(a), Texts(b));
        Assert.Equal(BarText, Bar(b));
        Assert.True(b.ImageQuality!.Noise > 15, $"噪声估计 {b.ImageQuality.Noise}");
        Assert.Contains(b.Findings, f => f.Code == "image_noisy");
        Assert.DoesNotContain(b.Zones.SelectMany(z => z.Findings), f => f.Code == "quality_below_min" && f.Verdict == EVerdict.Fail);
        Assert.DoesNotContain(a.Findings, f => f.Code == "image_noisy");
    }

    [Fact]
    public async Task Faint_low_contrast_print_keeps_codes_and_text_lines_whole()
    {
        (GrayImage lab, _) = LabelFactory.Standard();
        LabelFactory.LightenInk(lab, lab.Bounds, 170);
        GrayImage img = OnBackground(lab);
        InspectionReport a = await Inspect(new LabelInspector(TestEngines.Create()), OnBackground(LabelFactory.Standard().img));
        InspectionReport b = await Inspect(new LabelInspector(TestEngines.Create()), img);

        Assert.Equal(BarText, Bar(b));
        Assert.Contains(b.Zones, z => z.Kind == EZoneKind.QrCode && z.Recognition?.Text == "SN-0001");
        Assert.Equal(Texts(a), Texts(b));
        Assert.DoesNotContain(b.Zones, z => z.Kind == EZoneKind.Graphic && z.Rect.Area > img.Bounds.Area / 4);
    }

    [Fact]
    public async Task Local_glare_is_flagged_and_failures_under_it_become_review()
    {
        (GrayImage lab, StandardLayout l) = LabelFactory.Standard();
        // 反光盖住 QR 的一半：QR 读不出，但这不是印刷问题。
        ImageRect qr = l.Qr;
        for (int y = qr.Y - 10; y < qr.Y + qr.Height / 2; y++)
        {
            for (int x = qr.X - 10; x < qr.Right + 10; x++)
            {
                lab[x, y] = 255;
            }
        }

        GrayImage img = OnBackground(lab);
        InspectionReport r = await Inspect(new LabelInspector(TestEngines.Create()), img);

        Finding glare = Assert.Single(r.Findings, f => f.Code == "image_glare");
        Assert.Equal(EVerdict.Review, glare.Verdict);
        Assert.DoesNotContain(r.Zones.Where(z => z.Rect.Intersect(glare.Rect!.Value).Area > 0), z => z.Verdict == EVerdict.Fail);
        Assert.Equal(BarText, Bar(r));
    }

    [Fact]
    public void Noise_estimate_tracks_added_noise()
    {
        GrayImage img = OnBackground(LabelFactory.Standard().img);
        double clean = ImageOps.EstimateNoise(img, new ImageRect(150, 120, 900, 600));
        LabelFactory.AddNoise(img, 40);
        double noisy = ImageOps.EstimateNoise(img, new ImageRect(150, 120, 900, 600));
        Assert.True(clean < 2, $"干净图噪声估计 {clean}");
        // 两个均匀分布之和的一半：σ ≈ 40/√6 ≈ 16。
        Assert.InRange(noisy, 12, 20);
    }

    [Fact]
    public void Quarter_rotation_rect_mapping_round_trips()
    {
        var r = new ImageRect(10, 20, 30, 40);
        for (int t = 0; t < 4; t++)
        {
            ImageRect forward = ImageOps.RotateRect(r, t, 200, 100);
            Assert.Equal(r, ImageOps.UnrotateRect(forward, t, 200, 100));
        }
    }
}
