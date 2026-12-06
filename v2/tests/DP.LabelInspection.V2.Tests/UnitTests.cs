using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DP.LabelInspection.V2.Binding;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines.PaddleOcr;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Microsoft.ML.OnnxRuntime.Tensors;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

public class TextMatchingTests
{
    [Theory]
    [InlineData("AB12", "AB12", EMatchMode.Exact, true)]
    [InlineData("AB12", "ab12", EMatchMode.Exact, false)]
    [InlineData("AB12", "ab12", EMatchMode.IgnoreCase, true)]
    [InlineData("AB 12", "AB12", EMatchMode.IgnoreWhitespace, true)]
    [InlineData("AB12", "ＡＢ１２", EMatchMode.Normalized, true)]
    [InlineData("LOT1", "BATCH LOT1 OK", EMatchMode.Contains, true)]
    [InlineData("O0", "00", EMatchMode.Normalized, false)]
    public void Matches(string expected, string actual, EMatchMode mode, bool result)
    {
        Assert.Equal(result, TextMatching.Matches(expected, actual, mode));
    }

    [Fact]
    public void Similarity_never_one_unless_equal()
    {
        Assert.Equal(1, TextMatching.Similarity("ABC", "ABC", EMatchMode.Exact));
        Assert.True(TextMatching.Similarity("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "ABCDEFGHIJKLMNOPQRSTUVWXYz", EMatchMode.Exact) < 1);
    }

    [Fact]
    public void Extract_uses_first_group()
    {
        Assert.Equal("LOT123", TextMatching.Extract("(01)06912345678901(10)LOT123", @"\(10\)(\w+)"));
        Assert.Null(TextMatching.Extract("abc", @"\d+"));
    }

    [Fact]
    public void StripHri_removes_gs1_decoration()
    {
        Assert.Equal("0106912345678901", TextMatching.StripHri("(01) 06912345678901"));
        Assert.Equal("0106912345678901", TextMatching.StripHri("]C10106912345678901"));
    }
}

public class JobDataTests
{
    [Fact]
    public void Queue_skips_expired_and_rejects_duplicates()
    {
        var q = new JobDataQueue();
        DateTimeOffset now = DateTimeOffset.Now;
        q.Enqueue(new JobData("1", new Dictionary<string, string>(), now, now.AddSeconds(-1)));
        q.Enqueue(new JobData("2", new Dictionary<string, string>(), now, now.AddMinutes(5)));
        Assert.Throws<InvalidOperationException>(() => q.Enqueue(new JobData("2", new Dictionary<string, string>())));
        JobData? d = q.TryDequeue(now, out List<JobData> expired);
        Assert.Equal("2", d!.JobId);
        Assert.Single(expired);
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void Parse_key_values()
    {
        JobData d = JobData.Parse("J", "PartNo=AB=1\n# comment\n\nLot= x ");
        Assert.Equal("AB=1", d.Fields["PartNo"]);
        Assert.Equal(" x ", d.Fields["Lot"]);
        Assert.Throws<FormatException>(() => JobData.Parse("J", "novalue"));
    }

    [Fact]
    public void Snapshot_is_isolated_from_source()
    {
        var src = new Dictionary<string, string> { ["a"] = "1" };
        var d = new JobData("J", src);
        src["a"] = "2";
        Assert.Equal("1", d.Fields["a"]);
    }
}

public class RecipeTests
{
    [Fact]
    public void Roundtrip_preserves_everything()
    {
        var r = new InspectionRecipe { Name = "标签A", ImageWidth = 100, ImageHeight = 80, ZoningMode = EZoningMode.Hybrid };
        r.Zones.Add(new Zone { Id = "z1", Name = "码", Kind = EZoneKind.QrCode, Rect = new ImageRect(1, 2, 30, 40), Content = new ContentRule { Pattern = "SN-\\d+" } });
        r.Zones[0].Options.MinGrade = EGrade.B;
        r.Bindings.Add(new FieldBinding { TargetZoneId = "z1", SourceKey = "Serial", Match = EMatchMode.Normalized });
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        RecipeStore.Save(r, path);
        RecipeStore.Save(r, path);
        InspectionRecipe back = RecipeStore.Load(path);
        File.Delete(path);
        Assert.Equal("标签A", back.Name);
        Assert.Equal(EZoningMode.Hybrid, back.ZoningMode);
        Assert.Equal(new ImageRect(1, 2, 30, 40), back.Zones[0].Rect);
        Assert.Equal(EGrade.B, back.Zones[0].Options.MinGrade);
        Assert.Equal("SN-\\d+", back.Zones[0].Content.Pattern);
        Assert.Equal(EMatchMode.Normalized, back.Bindings[0].Match);
        Assert.DoesNotContain("\"right\"", RecipeStore.Serialize(r));
    }

    [Fact]
    public void Newer_schema_rejected()
    {
        Assert.Throws<InvalidDataException>(() => RecipeStore.Deserialize("{\"schemaVersion\": 99}"));
    }

    [Fact]
    public void Validator_reports_conflicts()
    {
        var r = new InspectionRecipe { ImageWidth = 100, ImageHeight = 100 };
        r.Zones.Add(new Zone { Id = "a", Kind = EZoneKind.Blank, Rect = new ImageRect(0, 0, 50, 50) });
        r.Zones.Add(new Zone { Id = "b", Kind = EZoneKind.Text, Rect = new ImageRect(40, 40, 50, 50), Content = new ContentRule { Pattern = "(" } });
        r.Zones.Add(new Zone { Id = "c", Kind = EZoneKind.Text, Rect = new ImageRect(90, 90, 50, 50) });
        r.Bindings.Add(new FieldBinding { Source = EBindingSource.Zone, SourceKey = "b" });
        RecipeValidation v = RecipeValidator.Validate(r);
        Assert.Contains(v.Errors, e => e.Contains("空白区与其他区域重叠"));
        Assert.Contains(v.Errors, e => e.Contains("正则无效"));
        Assert.Contains(v.Errors, e => e.Contains("超出图像范围"));
        Assert.Contains(v.Errors, e => e.Contains("必须指定目标区域"));
    }
}

public class PpOcrDecodeTests
{
    [Fact]
    public void Ctc_decode_collapses_repeats_and_blanks()
    {
        string[] tokens = { "", "A", "B", " " };
        int[] path = { 1, 1, 0, 1, 2, 2, 0, 3, 2 };
        var t = new DenseTensor<float>(new[] { 1, path.Length, tokens.Length });
        for (int i = 0; i < path.Length; i++)
        {
            for (int c = 0; c < tokens.Length; c++)
            {
                t[0, i, c] = c == path[i] ? 0.9f : 0.1f / 3;
            }
        }

        var r = PpOcrRecognizer.Decode(t, tokens);
        Assert.Equal("AAB B", r.Text);
        Assert.Equal(5, r.CharConfidences.Count);
        Assert.InRange(r.Confidence, 0.89, 0.91);
    }

    [Fact]
    public void Token_count_must_match_model()
    {
        var chars = new List<string> { "a", "b" };
        Assert.Equal(4, PpOcrRecognizer.BuildTokens(chars, 4, true).Length);
        Assert.Equal(3, PpOcrRecognizer.BuildTokens(chars, 3, true).Length);
        Assert.Throws<InvalidDataException>(() => PpOcrRecognizer.BuildTokens(chars, 10, true));
    }

    [Fact]
    public void Missing_model_file_throws_clear_error()
    {
        Assert.Throws<FileNotFoundException>(() => new PpOcrRecognizer("/nonexistent/rec.onnx"));
    }
}

public class SurfaceGradingTests
{
    [Fact]
    public void Blank_spot_detected_with_location()
    {
        GrayImage img = LabelFactory.Blank(200, 200);
        LabelFactory.AddNoise(img, 8);
        LabelFactory.FillRect(img, new ImageRect(100, 120, 5, 5), 60);
        var findings = new List<Finding>();
        QualityResult q = new BlankAreaGrader().Grade(img, new ImageRect(10, 10, 180, 180), 12, findings);
        Finding f = Assert.Single(findings);
        Assert.True(f.Rect!.Value.Contains(new ImageRect(100, 120, 5, 5)));
        Assert.Equal(EGrade.F, q.Letter);
    }

    [Fact]
    public void Clean_blank_area_is_A_despite_noise()
    {
        GrayImage img = LabelFactory.Blank(200, 200);
        LabelFactory.AddNoise(img, 10);
        var findings = new List<Finding>();
        QualityResult q = new BlankAreaGrader().Grade(img, new ImageRect(10, 10, 180, 180), 12, findings);
        Assert.Empty(findings);
        Assert.Equal(EGrade.A, q.Letter);
    }

    [Fact]
    public void Graphic_missing_and_extra_ink()
    {
        GrayImage golden = LabelFactory.Blank(300, 200);
        LabelFactory.FillRect(golden, new ImageRect(100, 60, 80, 60), 30);
        LabelFactory.FillRect(golden, new ImageRect(120, 80, 20, 20), 235);
        var zone = new ImageRect(90, 50, 100, 80);
        string reference = ImageOps.EncodeReference(golden.Crop(zone));

        GrayImage actual = golden.Clone();
        QualityResult ok = new GraphicGrader().Grade(actual, zone, reference, 6, 20, new List<Finding>());
        Assert.Equal(EGrade.A, ok.Letter);

        LabelFactory.FillRect(actual, new ImageRect(150, 90, 8, 8), 235);
        LabelFactory.FillRect(actual, new ImageRect(95, 52, 4, 8), 30);
        var findings = new List<Finding>();
        QualityResult bad = new GraphicGrader().Grade(actual, zone, reference, 6, 20, findings);
        Assert.Contains(findings, f => f.Code == "graphic_missing_ink");
        Assert.Contains(findings, f => f.Code == "graphic_extra_ink");
        Assert.Equal(EGrade.F, bad.Letter);
    }

    [Fact]
    public void Graphic_tolerates_small_shift()
    {
        GrayImage golden = LabelFactory.Blank(300, 200);
        LabelFactory.FillRect(golden, new ImageRect(100, 60, 80, 60), 30);
        var zone = new ImageRect(90, 50, 100, 80);
        string reference = ImageOps.EncodeReference(golden.Crop(zone));
        GrayImage shifted = LabelFactory.Blank(300, 200);
        LabelFactory.FillRect(shifted, new ImageRect(103, 58, 80, 60), 30);
        QualityResult q = new GraphicGrader().Grade(shifted, zone, reference, 6, 20, new List<Finding>());
        Assert.Equal(EGrade.A, q.Letter);
    }

    [Fact]
    public void Text_pinholes_and_low_contrast_lower_grade()
    {
        GrayImage img = LabelFactory.Blank(400, 120);
        ImageRect r = BitmapFont.Draw(img, "AB12345", 20, 30, 6);
        var lines = new[] { r.Inflate(4, 4) };
        QualityResult clean = new TextPrintGrader().Grade(img, lines, null, new List<Finding>());
        Assert.Equal(EGrade.A, clean.Letter);

        GrayImage holes = img.Clone();
        for (int x = r.X + 2; x < r.Right; x += 7)
        {
            for (int y = r.Y + 2; y < r.Bottom; y += 7)
            {
                if (holes[x, y] < 128 && holes[x - 2, y] < 128 && holes[x + 2, y] < 128 && holes[x, y - 2] < 128 && holes[x, y + 2] < 128)
                {
                    LabelFactory.FillRect(holes, new ImageRect(x - 1, y - 1, 2, 2), 235);
                }
            }
        }

        QualityResult pin = new TextPrintGrader().Grade(holes, lines, null, new List<Finding>());
        Assert.True(pin.Metrics.Single(m => m.Key == "void_ratio").Grade < 3, $"void grade {pin.Metrics.Single(m => m.Key == "void_ratio").Value}");

        GrayImage faint = img.Clone();
        LabelFactory.LightenInk(faint, r, 170);
        QualityResult low = new TextPrintGrader().Grade(faint, lines, null, new List<Finding>());
        Assert.True(low.Grade < 2, $"faint grade {low.Grade}");
    }
}
