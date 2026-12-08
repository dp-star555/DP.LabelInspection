using System;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Geometry;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

public class ColorAndGeometryTests
{
    private readonly ITestOutputHelper _out;

    public ColorAndGeometryTests(ITestOutputHelper output)
    {
        _out = output;
    }

    // ------------------------------------------------------------------ 颜色

    private static readonly ImageRect Swatch = new(300, 150, 200, 80);

    /// <summary>米白纸面上一行黑字 + 一块红色印刷（红字用色块模拟），可整体乘光源色温。</summary>
    private static ColorImage ColorLabel((byte R, byte G, byte B)? ink, double kr = 1, double kg = 1, double kb = 1)
    {
        int w = 640;
        int h = 360;
        var rgb = new byte[w * h * 3];
        GrayImage text = LabelFactory.Blank(w, h, 255);
        BitmapFont.Draw(text, "LOT 2024", 40, 40, 4);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                (double r, double g, double b) = (242, 238, 228);
                if (text[x, y] < 128)
                {
                    (r, g, b) = (25, 25, 28);
                }

                // 红色“文字”：色块里隔行留白，像笔画一样有纸面间隙。
                if (ink is { } c && Swatch.Contains(x, y) && (y / 6) % 2 == 0)
                {
                    (r, g, b) = (c.R, c.G, c.B);
                }

                int i = (y * w + x) * 3;
                rgb[i] = (byte)Math.Clamp(r * kr, 0, 255);
                rgb[i + 1] = (byte)Math.Clamp(g * kg, 0, 255);
                rgb[i + 2] = (byte)Math.Clamp(b * kb, 0, 255);
            }
        }

        return new ColorImage(w, h, rgb);
    }

    private static InspectionRecipe ColorRecipe(ColorImage reference)
    {
        var zone = new Zone { Id = "red", Name = "红字", Kind = EZoneKind.Color, Rect = Swatch.Inflate(10, 10) };
        (double, double, double)? white = ColorChecker.PaperWhite(reference, null);
        ColorMeasurement m = ColorChecker.Measure(reference, zone.Rect, white, EColorTarget.Ink)!;
        zone.Options.Color = new ColorCheckOptions
        {
            HasReference = true,
            ReferenceL = m.Color.L,
            ReferenceA = m.Color.A,
            ReferenceB = m.Color.B,
            ReferenceCoverage = m.Coverage,
            MaxDeltaE = 8,
        };
        var recipe = new InspectionRecipe { ImageWidth = reference.Width, ImageHeight = reference.Height, ZoningMode = EZoningMode.Manual };
        recipe.Zones.Add(zone);
        return recipe;
    }

    private async Task<ZoneResult> RunColor(InspectionRecipe recipe, ColorImage? color, GrayImage? gray = null)
    {
        var inspector = new LabelInspector(TestEngines.Create());
        GrayImage g = gray ?? color!.ToGray();
        InspectionReport r = await inspector.InspectAsync(new InspectionRequest(g, recipe) { Color = color });
        ZoneResult z = r.Zones.Single(x => x.ZoneId == "red");
        _out.WriteLine($"{z.Verdict} {string.Join(" | ", z.Findings.Select(f => f.Code + ":" + f.Message))} {string.Join(", ", z.Quality?.Metrics.Select(m => $"{m.Key}={m.Value}") ?? Array.Empty<string>())}");
        return z;
    }

    [Fact]
    public void Ciede2000_matches_reference_pair()
    {
        // Sharma 等人发布的 CIEDE2000 测试数据第 1 对：ΔE00 = 2.0425。
        double de = ColorScience.DeltaE2000(new LabColor(50, 2.6772, -79.7751), new LabColor(50, 0, -82.7485));
        Assert.Equal(2.0425, de, 3);
    }

    [Fact]
    public async Task Color_zone_passes_same_ink_and_survives_illuminant_change()
    {
        ColorImage reference = ColorLabel((200, 30, 35));
        InspectionRecipe recipe = ColorRecipe(reference);
        Assert.Equal(EVerdict.Pass, (await RunColor(recipe, reference)).Verdict);

        // 偏暖的光源 + 曝光低 15%：纸面白平衡后应当仍然通过。
        ColorImage warm = ColorLabel((200, 30, 35), 0.85, 0.80, 0.65);
        Assert.Equal(EVerdict.Pass, (await RunColor(recipe, warm)).Verdict);
    }

    [Fact]
    public async Task Color_zone_detects_wrong_and_missing_ink()
    {
        InspectionRecipe recipe = ColorRecipe(ColorLabel((200, 30, 35)));
        ZoneResult wrong = await RunColor(recipe, ColorLabel((40, 60, 190)));
        Assert.Equal(EVerdict.Fail, wrong.Verdict);
        Assert.Contains(wrong.Findings, f => f.Code == "color_mismatch");

        ZoneResult faded = await RunColor(recipe, ColorLabel((225, 150, 150)));
        Assert.Equal(EVerdict.Fail, faded.Verdict);

        ZoneResult missing = await RunColor(recipe, ColorLabel(null));
        Assert.Equal(EVerdict.Fail, missing.Verdict);
        Assert.Contains(missing.Findings, f => f.Code == "color_missing");
    }

    [Fact]
    public async Task Color_and_rectify_settings_survive_recipe_save_and_load()
    {
        ColorImage reference = ColorLabel((200, 30, 35));
        InspectionRecipe recipe = ColorRecipe(reference);
        recipe.Rectify = new RectifySettings { Mode = ERectifyMode.Cylinder, Axis = ECylinderAxis.Horizontal, CylinderRadius = 321, Margin = 9, OutputWidth = 640, OutputHeight = 400 };
        InspectionRecipe loaded = Persistence.RecipeStore.Deserialize(Persistence.RecipeStore.Serialize(recipe));

        Assert.Equal(ERectifyMode.Cylinder, loaded.Rectify.Mode);
        Assert.Equal(ECylinderAxis.Horizontal, loaded.Rectify.Axis);
        Assert.Equal(321, loaded.Rectify.CylinderRadius);
        Assert.Equal((640, 400, 9), (loaded.Rectify.OutputWidth, loaded.Rectify.OutputHeight, loaded.Rectify.Margin));
        Zone z = loaded.Zones.Single();
        Assert.Equal(EZoneKind.Color, z.Kind);
        Assert.True(z.Options.Color.HasReference);
        Assert.Equal(recipe.Zones[0].Options.Color.ReferenceA, z.Options.Color.ReferenceA, 6);

        // 存取后照样能检测（矫正关掉，避免依赖合成图的纸边）。
        loaded.Rectify.Mode = ERectifyMode.None;
        Assert.Equal(EVerdict.Pass, (await RunColor(loaded, reference)).Verdict);
    }

    [Fact]
    public async Task Color_zone_without_color_image_is_an_error_not_a_pass()
    {
        ColorImage reference = ColorLabel((200, 30, 35));
        ZoneResult z = await RunColor(ColorRecipe(reference), null, reference.ToGray());
        Assert.Equal(EVerdict.Error, z.Verdict);
        Assert.Contains(z.Findings, f => f.Code == "color_image_missing");
    }

    // ------------------------------------------------------------------ 透视 / 柱面

    private static InspectionRecipe StandardManualRecipe(StandardLayout l)
    {
        var recipe = new InspectionRecipe { ImageWidth = 900, ImageHeight = 600, ZoningMode = EZoningMode.Manual };
        recipe.Zones.Add(new Zone { Id = "bar", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = l.Barcode.Inflate(10, 8), Tasks = EZoneTasks.Recognize });
        recipe.Zones.Add(new Zone { Id = "qr", Name = "QR", Kind = EZoneKind.QrCode, Rect = l.Qr.Inflate(12, 12), Tasks = EZoneTasks.Recognize });
        return recipe;
    }

    /// <summary>把 900×600 的标签按给定四角投影到深色背景上（模拟斜拍）。</summary>
    private static GrayImage Project(GrayImage label, (double X, double Y)[] quad, int w, int h)
    {
        var src = new (double, double)[] { (0, 0), (label.Width - 1, 0), (label.Width - 1, label.Height - 1), (0, label.Height - 1) };
        double[] H = Rectifier.Homography(quad, src)!;
        var img = new GrayImage(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double d = H[6] * x + H[7] * y + 1;
                double u = (H[0] * x + H[1] * y + H[2]) / d;
                double v = (H[3] * x + H[4] * y + H[5]) / d;
                img[x, y] = u >= 0 && v >= 0 && u <= label.Width - 1 && v <= label.Height - 1 ? (byte)Math.Round(label.Sample(u, v)) : (byte)45;
            }
        }

        return img;
    }

    [Fact]
    public async Task Perspective_rectification_restores_manual_zones()
    {
        (GrayImage label, StandardLayout layout) = LabelFactory.Standard();
        var quad = new (double X, double Y)[] { (190, 150), (1120, 205), (1085, 850), (225, 795) };
        GrayImage shot = Project(label, quad, 1300, 1000);
        InspectionRecipe recipe = StandardManualRecipe(layout);
        recipe.Rectify = new RectifySettings { Mode = ERectifyMode.Perspective, OutputWidth = 900, OutputHeight = 600, Margin = 0 };

        RectifyResult rr = Rectifier.Apply(shot, null, recipe.Rectify);
        Assert.True(rr.Ok, rr.Message);
        for (int i = 0; i < 4; i++)
        {
            _out.WriteLine($"corner {i}: {rr.Corners[i]} expected {quad[i]}");
            Assert.InRange(Math.Abs(rr.Corners[i].X - quad[i].X) + Math.Abs(rr.Corners[i].Y - quad[i].Y), 0, 4);
        }

        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(shot, recipe));
        foreach (ZoneResult z in r.Zones)
        {
            _out.WriteLine($"{z.Name} {z.Verdict} '{z.Recognition?.Text}' {string.Join("|", z.Findings.Select(f => f.Code))}");
        }

        Assert.Equal("Perspective", r.Rectification);
        Assert.Equal("AB12345", r.Zones.Single(z => z.ZoneId == "bar").Recognition?.Text);
        Assert.Equal("SN-0001", r.Zones.Single(z => z.ZoneId == "qr").Recognition?.Text);

        // 不矫正：尺寸不符直接报错，不会在错位的坐标上“检测”。
        recipe.Rectify.Mode = ERectifyMode.None;
        InspectionReport raw = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(shot, recipe));
        Assert.Equal(EVerdict.Error, raw.Verdict);
    }

    [Fact]
    public async Task Cylinder_unwrap_restores_manual_zones()
    {
        (GrayImage label, StandardLayout layout) = LabelFactory.Standard();
        const double R = 600;
        const int W = 1100;
        const int H = 800;
        double cx = W / 2.0;
        var shot = new GrayImage(W, H);
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                double s = (x - cx) / R;
                byte v = 45;
                if (Math.Abs(s) < 1)
                {
                    double u = R * Math.Asin(s) + label.Width / 2.0;
                    double ly = y - 100;
                    if (u >= 0 && u <= label.Width - 1 && ly >= 0 && ly <= label.Height - 1)
                    {
                        v = (byte)Math.Round(label.Sample(u, ly));
                    }
                }

                shot[x, y] = v;
            }
        }

        InspectionRecipe recipe = StandardManualRecipe(layout);
        recipe.Rectify = new RectifySettings { Mode = ERectifyMode.Cylinder, CylinderRadius = R, OutputWidth = 900, OutputHeight = 600, Margin = 0 };
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(shot, recipe));
        foreach (ZoneResult z in r.Zones)
        {
            _out.WriteLine($"{z.Name} {z.Verdict} '{z.Recognition?.Text}' {string.Join("|", z.Findings.Select(f => f.Code))}");
        }

        Assert.Equal("AB12345", r.Zones.Single(z => z.ZoneId == "bar").Recognition?.Text);
        Assert.Equal("SN-0001", r.Zones.Single(z => z.ZoneId == "qr").Recognition?.Text);
    }

    [Fact]
    public async Task Rectification_without_a_label_fails_clearly()
    {
        var recipe = new InspectionRecipe { ZoningMode = EZoningMode.Auto, Rectify = new RectifySettings { Mode = ERectifyMode.Perspective } };
        var dark = new GrayImage(800, 600);
        InspectionReport r = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(dark, recipe));
        Assert.Equal(EVerdict.Fail, r.Verdict);
        Assert.Contains(r.Findings, f => f.Code == "rectify_failed");
    }
}
