using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

/// <summary>来自真实样本的问题：视野里有底纸纹理/设备背景、曝光偏暗、标点、读码器在文字上误读、版面偏移。</summary>
public class RealWorldRobustnessTests
{
    /// <summary>
    /// 在有纹理的背景上贴一张（可暗可亮的）标签，返回整图与标签位置。
    /// 背景按纸面亮度取更暗的一段随机纹理（标签比设备/底纸亮，这是现场的常态；暗曝光时两者一起变暗）。
    /// </summary>
    private static (GrayImage img, ImageRect label, StandardLayout layout) LabelOnBackground(byte paper = 235, int dx = 0, int dy = 0, int seed = 3)
    {
        (GrayImage lab, StandardLayout l) = LabelFactory.Standard();
        var img = new GrayImage(lab.Width + 300, lab.Height + 240);
        var rnd = new Random(seed);
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            img.Pixels[i] = (byte)rnd.Next(paper * 120 / 235, paper * 200 / 235);
        }

        int ox = 150 + dx;
        int oy = 120 + dy;
        for (int y = 0; y < lab.Height; y++)
        {
            for (int x = 0; x < lab.Width; x++)
            {
                int v = lab[x, y];
                img[ox + x, oy + y] = (byte)Math.Clamp(v * paper / 235, 0, 255);
            }
        }

        return (img, new ImageRect(ox, oy, lab.Width, lab.Height), l);
    }

    [Theory]
    [InlineData(235)]
    [InlineData(150)]
    public void Label_region_found_regardless_of_exposure(byte paper)
    {
        (GrayImage img, ImageRect label, _) = LabelOnBackground(paper);
        LabelRegion? r = LabelRegionFinder.Find(img);
        Assert.NotNull(r);
        Assert.True(label.Contains(r!.Bounds), $"{r.Bounds} 应在纸面 {label} 内");
        Assert.True(r.Bounds.Area > label.Area * 0.8, $"{r.Bounds} 应覆盖大部分纸面 {label}");
    }

    [Fact]
    public void Label_region_not_restricted_when_label_fills_frame()
    {
        (GrayImage img, _) = LabelFactory.Standard();
        Assert.Null(LabelRegionFinder.Find(img));
    }

    [Fact]
    public void Background_texture_does_not_create_zones_or_stray_ink()
    {
        (GrayImage img, ImageRect label, _) = LabelOnBackground(150);
        AutoZoningResult r = new AutoZoner().Propose(img, Array.Empty<ImageRect>(), new AutoZoningOptions(), TestEngines.Create(), default);
        Assert.All(r.Zones, z => Assert.True(label.Contains(z.Rect), $"{z.Kind} {z.Rect} 在纸面外"));
        Assert.DoesNotContain(r.Findings, f => f.Code == "stray_ink");
        Assert.Contains(r.Zones, z => z.Kind == EZoneKind.Barcode1D);
        Assert.Contains(r.Zones, z => z.Kind == EZoneKind.QrCode);
    }

    [Fact]
    public async Task Dim_exposure_is_normalized_to_paper()
    {
        (GrayImage img, _, _) = LabelOnBackground(150);
        var recipe = new InspectionRecipe { Name = "dim", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Auto };
        InspectionReport rep = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
        Assert.NotNull(rep.PaperGray);
        ZoneResult bar = rep.Zones.First(z => z.Kind == EZoneKind.Barcode1D);
        Assert.True(bar.Quality!.Letter >= EGrade.B, $"暗曝光不应导致条码等级大幅下降：{bar.Quality.Letter}");
    }

    [Fact]
    public void Text_line_is_not_bar_structure()
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect text = BitmapFont.Draw(img, "1260535011", 20, 40, 5);
        ImageRect bars = LabelFactory.DrawCode128(img, "AB12", 20, 110, 2, 60);
        Assert.False(BarStructure.LooksLinear(img, text));
        Assert.True(BarStructure.LooksLinear(img, bars));
    }

    [Fact]
    public void Punctuation_next_to_text_is_not_stray_ink()
    {
        GrayImage img = LabelFactory.Blank(700, 300);
        BitmapFont.Draw(img, "PN", 40, 60, 5);
        LabelFactory.FillRect(img, new ImageRect(110, 70, 6, 6), 20);
        LabelFactory.FillRect(img, new ImageRect(110, 85, 6, 6), 20);
        BitmapFont.Draw(img, "AB12345", 130, 60, 5);
        LabelFactory.FillRect(img, new ImageRect(400, 220, 7, 7), 20);
        AutoZoningResult r = new AutoZoner().Propose(img, Array.Empty<ImageRect>(), new AutoZoningOptions(), TestEngines.Create(), default);
        Finding stray = Assert.Single(r.Findings, f => f.Code == "stray_ink");
        Assert.True(stray.Rect!.Value.X >= 395, "只有远离文字的墨点才是杂墨");
    }

    [Fact]
    public async Task Whole_label_model_finds_small_defect_and_ignores_variable_codes()
    {
        var goods = new List<GrayImage>();
        for (int i = 0; i < 3; i++)
        {
            (GrayImage g, _, _) = LabelOnBackground(235, dx: i * 3 - 3, dy: 2 - i * 2, seed: 10 + i);
            goods.Add(g);
        }

        (AnomalyModel model, ImageRect rect) = AnomalyTrainer.TrainLabel(goods);

        async Task<ZoneResult> Inspect(GrayImage img)
        {
            var recipe = new InspectionRecipe { Name = "m", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Auto, LabelModel = model, LabelModelRect = rect };
            InspectionReport rep = await new LabelInspector(TestEngines.Create()).InspectAsync(new InspectionRequest(img, recipe));
            return rep.Zones.Single(z => z.ZoneId == "label-model");
        }

        (GrayImage ok, _, _) = LabelOnBackground(235, dx: 4, dy: -3, seed: 99);
        ZoneResult okRes = await Inspect(ok);
        Assert.Equal(EVerdict.Pass, okRes.Verdict);

        (GrayImage ng, ImageRect label, StandardLayout l) = LabelOnBackground(235, dx: 4, dy: -3, seed: 99);
        // 第二行（批次）是固定内容；第一行含料号，会被识别为条码的人读文字而按可变内容排除。
        ImageRect line = l.Line2.Offset(label.X, label.Y);
        // 擦掉 “L” 竖笔的一段（断笔），另在空白处点一个小墨点。
        LabelFactory.FillRect(ng, new ImageRect(line.X, line.Y + 8, 4, 10), 235);
        LabelFactory.FillRect(ng, new ImageRect(line.Right + 40, line.Y + 8, 5, 5), 30);
        ZoneResult ngRes = await Inspect(ng);
        Assert.Equal(EVerdict.Fail, ngRes.Verdict);
        Assert.Contains(ngRes.Findings, f => f.Code == "anomaly" && f.Rect!.Value.Intersect(line).Area > 0);
        Assert.Contains(ngRes.Findings, f => f.Code == "anomaly" && f.Rect!.Value.X > line.Right);
    }

    [Fact]
    public async Task Label_rotated_90_degrees_is_inspected_upright_and_mapped_back()
    {
        (GrayImage upright, StandardLayout l) = LabelFactory.Standard();
        GrayImage rotated = LabelFactory.Rotate90(upright);
        Assert.False(TextOrientation.IsVertical(upright));
        Assert.True(TextOrientation.IsVertical(rotated));

        var recipe = new InspectionRecipe { Name = "rot", ImageWidth = rotated.Width, ImageHeight = rotated.Height, ZoningMode = EZoningMode.Auto };
        var inspector = new LabelInspector(TestEngines.Create());
        InspectionReport a = await inspector.InspectAsync(new InspectionRequest(upright, recipe));
        InspectionReport b = await inspector.InspectAsync(new InspectionRequest(rotated, recipe));
        Assert.Equal(0, a.Rotation);
        // 标签被顺时针转了 90°：检测前需再顺时针转 270° 才是正的（文字行定横竖，码的读向定正反）。
        Assert.Equal(270, b.Rotation);
        Assert.Equal(a.Zones.Count(z => z.Kind == EZoneKind.Text), b.Zones.Count(z => z.Kind == EZoneKind.Text));
        Assert.Equal(a.Zones.First(z => z.Kind == EZoneKind.Barcode1D).Recognition!.Text, b.Zones.First(z => z.Kind == EZoneKind.Barcode1D).Recognition!.Text);

        // 坐标换算回原（旋转后的）图：条码区应落在旋转后条码的位置上（竖条变横条）。
        var barInRotated = new ImageRect(upright.Height - l.Barcode.Bottom, l.Barcode.X, l.Barcode.Height, l.Barcode.Width);
        ZoneResult bar = b.Zones.First(z => z.Kind == EZoneKind.Barcode1D);
        Assert.True(bar.Rect.Intersect(barInRotated).Area > barInRotated.Area * 0.8, $"{bar.Rect} vs {barInRotated}");
        Assert.All(b.Zones, z => Assert.True(rotated.Bounds.Contains(z.Rect), $"{z.Rect} 超出图像"));
    }
}
