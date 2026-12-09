using System;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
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

/// <summary>字符多维度分析：每种单字缺陷落在对应维度上，成像变化（整体模糊、欠曝）不被当成单字缺陷。</summary>
public class CharacterDimensionTests
{
    private const string Text = "8080808";
    private const int Scale = 5;
    private const int Pitch = 6 * Scale;
    private const int X0 = 60;
    private const int Y0 = 60;
    private readonly ITestOutputHelper _out;

    public CharacterDimensionTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private static (GrayImage Img, ImageRect Text) Label()
    {
        GrayImage img = LabelFactory.Blank(400, 160);
        ImageRect r = BitmapFont.Draw(img, Text, X0, Y0, Scale);
        LabelFactory.AddNoise(img, 4, 11);
        return (img, r);
    }

    private static ImageRect CharRect(int i)
    {
        return new ImageRect(X0 + i * Pitch, Y0, 5 * Scale, 7 * Scale);
    }

    private async Task<ZoneResult> Run(GrayImage img, ImageRect text)
    {
        var recipe = new InspectionRecipe { Name = "dims", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "t", Name = "字符", Kind = EZoneKind.Text, Tasks = EZoneTasks.Grade, Rect = text.Inflate(14, 14) };
        zone.Content.Expected = Text;
        recipe.Zones.Add(zone);
        InspectionReport report = await new LabelInspector(new InspectionEngines()).InspectAsync(new InspectionRequest(img, recipe));
        ZoneResult z = report.Zones.Single();
        foreach (CharacterResult c in z.Characters)
        {
            _out.WriteLine($"#{c.Index} '{c.Char}' " + string.Join(" ", c.Dimensions.Select(d => $"{d.Name}={d.Grade:F1}[{d.Note}]")));
        }

        return z;
    }

    private static DimensionScore Dim(CharacterResult c, string key)
    {
        return Assert.Single(c.Dimensions, d => d.Key == key);
    }

    private static void AssertOthersClean(ZoneResult z, int except, string key)
    {
        foreach (CharacterResult c in z.Characters.Where(c => c.Index != except))
        {
            DimensionScore? d = c.Dimensions.FirstOrDefault(d => d.Key == key);
            Assert.True(d == null || d.Grade >= 2.5, $"#{c.Index} {key} {d?.Grade} {d?.Note}");
        }
    }

    [Fact]
    public async Task Clean_print_has_no_flagged_dimension_and_summaries_are_analysis_only()
    {
        (GrayImage img, ImageRect r) = Label();
        ZoneResult z = await Run(img, r);
        Assert.Equal(7, z.Characters.Count);
        foreach (CharacterResult c in z.Characters)
        {
            Assert.All(c.Dimensions.Where(d => d.Key != CharacterDimensions.Readability), d => Assert.True(d.Grade >= 2.5, $"#{c.Index} {d.Name} {d.Grade} {d.Note}"));
        }

        var keys = z.Quality!.Dimensions.Select(d => d.Key).ToList();
        foreach (string k in new[] { CharacterDimensions.Contrast, CharacterDimensions.Stroke, CharacterDimensions.Edge, CharacterDimensions.Shape, CharacterDimensions.Position, CharacterDimensions.Integrity })
        {
            Assert.Contains(k, keys);
        }

        Assert.All(z.Quality.Dimensions, d => Assert.False(d.Graded));
    }

    [Fact]
    public async Task Pinholes_in_one_character_are_an_integrity_problem_of_that_character()
    {
        (GrayImage img, ImageRect r) = Label();
        ImageRect c = CharRect(2);
        // “8”顶横（第 0 行，5px 高）和左竖里打 6 个 2×2 的针孔。
        foreach ((int dx, int dy) in new[] { (7, 1), (12, 1), (1, 7), (1, 11), (1, 22), (21, 22) })
        {
            LabelFactory.FillRect(img, new ImageRect(c.X + dx, c.Y + dy, 2, 2), 235);
        }

        ZoneResult z = await Run(img, r);
        DimensionScore d = Dim(z.Characters[2], CharacterDimensions.Integrity);
        Assert.True(d.Grade < 2.5, d.Note);
        Assert.True(d.Note!.Contains("针孔") || d.Note.Contains("空洞"), d.Note);
        AssertOthersClean(z, 2, CharacterDimensions.Integrity);
    }

    [Fact]
    public async Task Character_printed_higher_than_the_line_is_a_position_problem()
    {
        (GrayImage img, ImageRect r) = Label();
        ImageRect c = CharRect(3);
        GrayImage src = img.Clone();
        LabelFactory.FillRect(img, c.Inflate(1, 6).ClampTo(img.Width, img.Height), 235);
        for (int y = c.Y; y < c.Bottom; y++)
        {
            for (int x = c.X; x < c.Right; x++)
            {
                img[x, y - 5] = src[x, y];
            }
        }

        ZoneResult z = await Run(img, r);
        DimensionScore d = Dim(z.Characters[3], CharacterDimensions.Position);
        Assert.True(d.Grade < 2.5, d.Note);
        Assert.Contains("基线", d.Note);
        AssertOthersClean(z, 3, CharacterDimensions.Position);
    }

    [Fact]
    public async Task One_blurred_character_is_an_edge_problem_but_a_blurred_image_is_not()
    {
        (GrayImage img, ImageRect r) = Label();
        ImageRect c = CharRect(4).Inflate(3, 3);
        GrayImage blurred = ImageOps.GaussianBlur(img, 1.6);
        for (int y = c.Y; y < c.Bottom; y++)
        {
            for (int x = c.X; x < c.Right; x++)
            {
                img[x, y] = blurred[x, y];
            }
        }

        ZoneResult z = await Run(img, r);
        DimensionScore d = Dim(z.Characters[4], CharacterDimensions.Edge);
        Assert.True(d.Grade < 2.5, d.Note);
        AssertOthersClean(z, 4, CharacterDimensions.Edge);

        (GrayImage clean, _) = Label();
        ZoneResult all = await Run(ImageOps.GaussianBlur(clean, 1.0), r);
        AssertOthersClean(all, -1, CharacterDimensions.Edge);
    }

    [Fact]
    public async Task Print_contrast_signal_does_not_change_with_exposure()
    {
        (GrayImage img, ImageRect r) = Label();
        ZoneResult bright = await Run(img, r);
        GrayImage dark = img.Clone();
        for (int i = 0; i < dark.Pixels.Length; i++)
        {
            dark.Pixels[i] = (byte)Math.Round(dark.Pixels[i] * 0.45);
        }

        ZoneResult dim = await Run(dark, r);
        for (int i = 0; i < 7; i++)
        {
            double a = Dim(bright.Characters[i], CharacterDimensions.Contrast).Value!.Value;
            double b = Dim(dim.Characters[i], CharacterDimensions.Contrast).Value!.Value;
            Assert.True(Math.Abs(a - b) < 0.05, $"#{i} {a} vs {b}");
        }
    }
}
