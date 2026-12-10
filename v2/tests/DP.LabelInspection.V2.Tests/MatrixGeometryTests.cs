using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;
using Xunit.Abstractions;

namespace DP.LabelInspection.V2.Tests;

/// <summary>二维码在小模块、旋转、透视、贴边杂点下的网格与评级；一维码条空全被填没时的测量。</summary>
public class MatrixGeometryTests
{
    private readonly ITestOutputHelper _out;

    public MatrixGeometryTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private QualityResult Grade(GrayImage img, ImageRect r, EZoneKind kind, List<Finding> findings)
    {
        BarcodeReading? reading = new ZxingBarcodeReader().Read(img, kind, default).FirstOrDefault();
        _out.WriteLine("decoded=" + reading?.Text);
        QualityResult q = new MatrixCodeGrader().Grade(img, r.Inflate(12, 12).ClampTo(img.Width, img.Height), reading, reading != null, true, findings, expectDataMatrix: kind == EZoneKind.DataMatrix);
        _out.WriteLine($"{q.Method} grade={q.Grade:F2} {q.Letter} limiting={q.LimitingMetric}");
        foreach (QualityMetric m in q.Metrics)
        {
            _out.WriteLine($"  {m.Key,-22} {m.Value,10:F3} grade={m.Grade:F2} info={m.Informational} {m.Note}");
        }

        foreach (Finding f in findings)
        {
            _out.WriteLine(f.ToString());
        }

        return q;
    }

    private static double Metric(QualityResult q, string key)
    {
        return q.Metrics.Single(m => m.Key == key).Value;
    }

    /// <summary>真实相机透视（绕水平轴）：上边宽 ×(1-k)、下边 ×(1+k)，行距随远近变化。</summary>
    private static GrayImage Keystone(GrayImage src, double k)
    {
        var dst = new GrayImage(src.Width, src.Height);
        double cx = src.Width / 2.0;
        double h = src.Height;
        double a = -2 * k / (1 + k);
        for (int y = 0; y < src.Height; y++)
        {
            double v = y / (h * (1 + a) - a * y);
            double scale = (1 - k) / (1 + a * v);
            for (int x = 0; x < src.Width; x++)
            {
                dst[x, y] = (byte)Math.Round(src.Sample(cx + (x - cx) / scale, v * h));
            }
        }

        return dst;
    }

    private static GrayImage Rotate(GrayImage src, double degrees)
    {
        double a = degrees * Math.PI / 180;
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        double cx = src.Width / 2.0;
        double cy = src.Height / 2.0;
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                dst[x, y] = (byte)Math.Round(src.Sample(c * (x - cx) + s * (y - cy) + cx, -s * (x - cx) + c * (y - cy) + cy));
            }
        }

        return dst;
    }

    [Fact]
    public void Small_module_datamatrix_counts_grid_and_is_not_failed_for_resolution()
    {
        GrayImage img = LabelFactory.Blank(200, 200);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "LOT2026120800123", 60, 60, module: 3);
        LabelFactory.AddNoise(img, 6);
        QualityResult q = Grade(img, r, EZoneKind.DataMatrix, new List<Finding>());
        Assert.Contains("DataMatrix 模块网格", q.Method);
        Assert.Equal(r.Width / 3, (int)Metric(q, "grid_size"));
        // 3px 模块 < 5px：调制比/网格不均匀度受相机分辨率限制，只供参考。
        Assert.True(q.Metrics.Single(m => m.Key == "modulation").Informational);
        Assert.True(q.Grade >= 3);
    }

    [Fact]
    public void Slightly_rotated_datamatrix_still_builds_grid_and_detects_compression()
    {
        GrayImage img = LabelFactory.Blank(300, 300);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "LOT2026120800123", 110, 110, module: 5);
        GrayImage rot = Rotate(img, 3);
        QualityResult q = Grade(rot, r.Inflate(6, 6), EZoneKind.DataMatrix, new List<Finding>());
        Assert.Contains("DataMatrix 模块网格", q.Method);
        Assert.Equal(16, (int)Metric(q, "grid_size"));
        Assert.Equal(EGrade.A, q.Letter);

        // 同样旋转 3°，但横向压缩 15%：轴向不均匀度照样测得出来。
        GrayImage squeezed = LabelFactory.Blank(300, 300);
        for (int y = 0; y < 300; y++)
        {
            for (int x = 0; x < 300; x++)
            {
                squeezed[x, y] = (byte)Math.Round(img.Sample(110 + (x - 110) / 0.85, y));
            }
        }

        QualityResult qs = Grade(Rotate(squeezed, 3), r.Inflate(6, 6), EZoneKind.DataMatrix, new List<Finding>());
        Assert.InRange(Metric(qs, "axial_nonuniformity"), 0.12, 0.20);
        Assert.True(qs.Grade <= 1);
    }

    [Fact]
    public void Speck_touching_datamatrix_does_not_break_grid()
    {
        GrayImage img = LabelFactory.Blank(200, 200);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "LOT2026120800123", 60, 60, module: 5);
        // 左侧 L 实线边外 2px 处一个 2×2 杂点：并块会把外接框撑出去。
        LabelFactory.FillRect(img, new ImageRect(r.X - 4, r.Y + 30, 2, 2), 90);
        QualityResult q = Grade(img, r, EZoneKind.DataMatrix, new List<Finding>());
        Assert.Contains("DataMatrix 模块网格", q.Method);
        Assert.Equal(16, (int)Metric(q, "grid_size"));
        Assert.True(q.Grade >= 3);
    }

    [Fact]
    public void Perspective_datamatrix_is_review_not_print_failure()
    {
        GrayImage img = LabelFactory.Blank(200, 200);
        ImageRect r = LabelFactory.DrawDataMatrix(img, "LOT2026120800123", 60, 60, module: 5);
        GrayImage tilted = Keystone(img, 0.08);
        var findings = new List<Finding>();
        QualityResult q = Grade(tilted, r.Inflate(6, 6), EZoneKind.DataMatrix, findings);
        Assert.Equal(16, (int)Metric(q, "grid_size"));
        Assert.True(Metric(q, "perspective") > MatrixCodeGrader.PerspectiveLimit * 100);
        Assert.Contains(findings, f => f.Code == "code_perspective" && f.Verdict == EVerdict.Review);
        Assert.True(q.Metrics.Single(m => m.Key == "axial_nonuniformity").Informational);
        Assert.True(q.Grade >= 3);

        // 正对拍摄时透视度接近 0，不报复核。
        var flat = new List<Finding>();
        QualityResult q0 = Grade(img, r, EZoneKind.DataMatrix, flat);
        Assert.True(Metric(q0, "perspective") < 1);
        Assert.DoesNotContain(flat, f => f.Code == "code_perspective");
    }

    [Fact]
    public void Perspective_qr_with_alignment_pattern_samples_through_homography()
    {
        GrayImage img = LabelFactory.Blank(240, 240);
        // 版本 3（29×29，有校正图形）。
        ImageRect r = LabelFactory.DrawQr(img, "SN:0001-ABCDEFG;LOT:20261208;PN:88-1024", 76, 76, module: 3);
        GrayImage tilted = Keystone(img, 0.08);
        var findings = new List<Finding>();
        QualityResult q = Grade(tilted, r.Inflate(8, 8), EZoneKind.QrCode, findings);
        Assert.Equal(29, (int)Metric(q, "grid_size"));
        Assert.Equal(0, Metric(q, "fixed_pattern_damage"));
        Assert.Contains(findings, f => f.Code == "code_perspective");
        Assert.True(q.Grade >= 3);
    }

    [Fact]
    public void Compressed_qr_is_not_mistaken_for_perspective()
    {
        GrayImage img = LabelFactory.Blank(240, 240);
        ImageRect r = LabelFactory.DrawQr(img, "SN-0001-ABCDEFG-2026", 60, 60, module: 5);
        var squeezed = LabelFactory.Blank(240, 240);
        for (int y = 0; y < 240; y++)
        {
            for (int x = 0; x < 240; x++)
            {
                squeezed[x, y] = (byte)Math.Round(img.Sample(60 + (x - 60) / 0.85, y));
            }
        }

        var findings = new List<Finding>();
        QualityResult q = Grade(squeezed, r, EZoneKind.QrCode, findings);
        Assert.True(Metric(q, "perspective") < MatrixCodeGrader.PerspectiveLimit * 100);
        Assert.DoesNotContain(findings, f => f.Code == "code_perspective");
        Assert.InRange(Metric(q, "axial_nonuniformity"), 0.12, 0.20);
        Assert.True(q.Grade <= 1);
    }

    [Fact]
    public void Fully_filled_linear_barcode_is_still_measured_against_reference()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345678", 100, 100, module: 3, height: 90);
        double reference = new LinearBarcodeGrader().Grade(img, r.Inflate(4, 4), true, EBarcodeSymbology.Code128, true, new List<Finding>())
            .Metrics.Single(m => m.Key == "symbol_aspect").Value;

        // 压缩到 55% 且条空全被墨填没：只剩一块实心墨迹，读不出也测不到条空。
        GrayImage bad = LabelFactory.Blank();
        var block = new ImageRect(100, 100, (int)Math.Round(r.Width * 0.55), r.Height);
        LabelFactory.FillRect(bad, block, 25);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader { ReferenceAspect = reference }.Grade(bad, block.Inflate(30, 6), false, EBarcodeSymbology.Code128, true, findings);
        foreach (Finding f in findings)
        {
            _out.WriteLine(f.ToString());
        }

        _out.WriteLine($"reference={reference:F4} block={block}");
        Assert.Contains(findings, f => f.Code == "barcode_structure_missing" && f.Message.Contains("实心墨迹"));
        Assert.Contains(findings, f => f.Code == "barcode_compressed");
        Assert.InRange(Metric(q, "width_deviation"), 0.40, 0.50);
    }
}
