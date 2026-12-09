using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

/// <summary>逐字结果与字符缺陷分类（粘连 / 断笔 / 漏印 / 多印）。</summary>
public class CharacterQualityTests
{
    private const int Scale = 5;
    private const int Pitch = 6 * Scale;
    private readonly ITestOutputHelper _out;

    public CharacterQualityTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private static (GrayImage img, ImageRect text) Label(string text, int seed = 7)
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, text, 60, 60, Scale);
        LabelFactory.AddNoise(img, 4, seed);
        return (img, r);
    }

    private async Task<ZoneResult> Run(GrayImage img, ImageRect text, string? expected, bool recognize)
    {
        var recipe = new InspectionRecipe { Name = "c", ImageWidth = 600, ImageHeight = 200, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "t", Name = "字符", Kind = EZoneKind.Text, Rect = text.Inflate(12, 12) };
        zone.Content.Expected = expected;
        zone.Tasks = recognize ? EZoneTasks.Recognize | EZoneTasks.Grade : EZoneTasks.Grade;
        recipe.Zones.Add(zone);
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = new FontRecognizer() };
        InspectionReport report = await new LabelInspector(engines).InspectAsync(new InspectionRequest(img, recipe));
        _out.WriteLine(string.Join(", ", report.Zones.Select(x => x.ZoneId + ":" + x.Kind)) + " | " + string.Join("; ", report.Findings));
        ZoneResult z = report.Zones.Single(x => x.ZoneId == "t");
        _out.WriteLine($"{z.Verdict} {z.Recognition?.Text} q={z.Quality?.Letter} limiting={z.Quality?.LimitingMetric}");
        foreach (CharacterResult c in z.Characters)
        {
            _out.WriteLine($"  #{c.Index} '{c.Char}' {c.Letter} {c.Grade:F2} {c.Defect} {c.Detail} void={c.VoidRatio} sharp={c.Sharpness} stroke={c.StrokeDeviation} conf={c.Confidence}");
        }

        foreach (Finding f in z.Findings)
        {
            _out.WriteLine("  " + f);
        }

        return z;
    }

    [Fact]
    public async Task Good_print_gives_one_good_result_per_character()
    {
        (GrayImage img, ImageRect r) = Label("AB12345");
        ZoneResult z = await Run(img, r, null, recognize: true);
        Assert.Equal(7, z.Characters.Count);
        Assert.Equal("AB12345", string.Concat(z.Characters.Select(c => c.Char)));
        Assert.All(z.Characters, c => Assert.True(c.Grade >= 2.5, $"{c.Char} {c.Grade} {c.Detail}"));
        Assert.All(z.Characters, c => Assert.Equal(ECharDefect.None, c.Defect));
        Assert.Contains(z.Quality!.Metrics, m => m.Key == "char_structure" && m.Value == 0 && m.Grade == 4);
        Assert.Equal(EVerdict.Pass, z.Verdict);
    }

    [Fact]
    public async Task Touching_characters_are_reported_as_touching()
    {
        (GrayImage img, ImageRect r) = Label("AB12345");
        // 第 3、4 字（“1”“2”）底部之间的空隙用墨连起来。
        LabelFactory.FillRect(img, new ImageRect(r.X + 2 * Pitch + 4 * Scale - 1, r.Y + 6 * Scale, 2 * Scale + 2, Scale), 20);
        ZoneResult z = await Run(img, r, "AB12345", recognize: false);
        Finding f = Assert.Single(z.Findings, f => f.Code == "text_touching");
        Assert.Contains("12", f.Message);
        Assert.Equal(EVerdict.Fail, z.Verdict);
        CharacterResult c = Assert.Single(z.Characters, c => c.Defect == ECharDefect.Touching);
        Assert.Equal("12", c.Char);
    }

    [Fact]
    public async Task Character_split_in_two_is_reported_as_broken()
    {
        (GrayImage img, ImageRect r) = Label("AB1N5");
        // 擦掉“N”中间三列，左右两竖断开成两块。
        LabelFactory.FillRect(img, new ImageRect(r.X + 3 * Pitch + Scale, r.Y - 2, 3 * Scale, 7 * Scale + 4), 235);
        ZoneResult z = await Run(img, r, "AB1N5", recognize: false);
        Finding f = Assert.Single(z.Findings, f => f.Code == "text_broken");
        Assert.Contains("N", f.Message);
        Assert.Contains(z.Characters, c => c.Char == "N" && c.Defect == ECharDefect.Broken);
        Assert.Equal(EVerdict.Fail, z.Verdict);
    }

    [Fact]
    public async Task Missing_character_is_reported_with_estimated_position()
    {
        (GrayImage img, ImageRect r) = Label("AB12345");
        LabelFactory.FillRect(img, new ImageRect(r.X + 4 * Pitch - 1, r.Y - 2, 5 * Scale + 2, 7 * Scale + 4), 235);
        ZoneResult z = await Run(img, r, "AB12345", recognize: false);
        Finding f = Assert.Single(z.Findings, f => f.Code == "text_missing_char");
        Assert.Contains("3", f.Message);
        Assert.NotNull(f.Rect);
        Assert.InRange(f.Rect!.Value.CenterX, r.X + 4 * Pitch - 5, r.X + 5 * Pitch);
        Assert.Contains(z.Characters, c => c.Char == "3" && c.Defect == ECharDefect.Missing);
    }

    [Fact]
    public async Task Structural_defect_from_ocr_identity_is_only_review()
    {
        (GrayImage img, ImageRect r) = Label("AB1N5");
        LabelFactory.FillRect(img, new ImageRect(r.X + 3 * Pitch + Scale, r.Y - 2, 3 * Scale, 7 * Scale + 4), 235);
        // 识别器读出的文字和实际字块数对不上时，可能是识别错，不直接判 NG。
        ZoneResult z = await Run(img, r, null, recognize: true);
        Assert.DoesNotContain(z.Findings, f => f.Code is "text_broken" or "text_touching" or "text_missing_char" && f.Verdict == EVerdict.Fail);
    }

    [Fact]
    public void Aligner_keeps_proportional_widths_one_to_one()
    {
        // 窄字“1”“I”与宽字“W”数量对得上时不改判。
        var blocks = new[] { new ImageRect(0, 0, 8, 40), new ImageRect(14, 0, 26, 40), new ImageRect(46, 0, 36, 40), new ImageRect(88, 0, 9, 40) };
        var units = CharacterAligner.Align(blocks, new[] { "1", "A", "W", "I" });
        Assert.All(units, u => Assert.Equal(EAlignOp.Match, u.Op));
    }

    [Fact]
    public void Aligner_allows_multi_part_cjk_characters()
    {
        // “川”没有字库时切成三块，属于正常字形。
        var blocks = new[] { new ImageRect(0, 0, 30, 40), new ImageRect(40, 0, 6, 40), new ImageRect(52, 0, 6, 40), new ImageRect(64, 0, 6, 40), new ImageRect(80, 0, 30, 40) };
        var units = CharacterAligner.Align(blocks, new[] { "A", "川", "B" });
        Assert.Equal(3, units.Count);
        Assert.All(units, u => Assert.Equal(EAlignOp.Match, u.Op));
    }

    [Fact]
    public async Task Punctuation_in_known_text_is_not_a_spot()
    {
        // 冒号的两个点远小于正常字符：内容里有冒号时不算飞墨/杂点，不应把等级拉低。
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, "AB 12", 60, 60, Scale);
        LabelFactory.FillRect(img, new ImageRect(126, 70, 4, 4), 20);
        LabelFactory.FillRect(img, new ImageRect(126, 86, 4, 4), 20);
        LabelFactory.AddNoise(img, 4, 7);
        ZoneResult z = await Run(img, r, "AB:12", recognize: false);
        Assert.DoesNotContain(z.Findings, f => f.Code == "text_spot");
        Assert.True(z.Quality!.Metrics.Single(m => m.Key == "spots").Grade >= 3.5);
        Assert.NotEqual(EVerdict.Fail, z.Verdict);
    }

    [Fact]
    public void Aligner_sizes_cjk_by_cjk_height_in_mixed_lines()
    {
        // “批次号20241208”：数字多，块高中位数是数字高；左右结构的中文字切成两半时仍应整字配对，不出现多印/漏印。
        var blocks = new List<ImageRect>
        {
            new(49, 0, 15, 37), new(66, 0, 22, 37), // 批 = 扌 + 比
            new(90, 0, 10, 36), new(102, 0, 24, 37), // 次 = 冫 + 欠
            new(129, 0, 37, 36), // 号
        };
        for (int i = 0; i < 8; i++)
        {
            blocks.Add(new ImageRect(170 + 24 * i, 8, 20, 28));
        }

        var units = CharacterAligner.Align(blocks, new[] { "批", "次", "号", "2", "0", "2", "4", "1", "2", "0", "8" });
        Assert.Equal(11, units.Count);
        Assert.All(units, u => Assert.Equal(EAlignOp.Match, u.Op));
        Assert.Equal(2, units[0].Blocks.Length);
    }

    [Fact]
    public void Hyphen_does_not_swallow_neighbouring_pieces()
    {
        // “1-0”里“0”被竖向白线断开：断开的左半块不能并进紧挨着的“-”。
        // 实测几何（DejaVu Serif Bold 40px “31-0042”）。
        var blocks = new[]
        {
            new ImageRect(202, 0, 22, 30), new ImageRect(232, 0, 19, 30), new ImageRect(257, 13, 12, 5),
            new ImageRect(273, 0, 10, 30), new ImageRect(287, 0, 10, 30), new ImageRect(301, 0, 24, 30),
            new ImageRect(329, 0, 24, 30), new ImageRect(358, 0, 21, 30),
        };
        var units = CharacterAligner.Align(blocks, new[] { "3", "1", "-", "0", "0", "4", "2" });
        AlignedUnit dash = units.Single(u => u.Chars.SequenceEqual(new[] { 2 }));
        Assert.Equal(EAlignOp.Match, dash.Op);
        Assert.Single(dash.Blocks);
        Assert.Contains(units, u => u.Op == EAlignOp.Broken && u.Chars.SequenceEqual(new[] { 3 }));
    }
}
