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

public class BarcodeGradingTests
{
    private readonly ITestOutputHelper _out;

    public BarcodeGradingTests(ITestOutputHelper output)
    {
        _out = output;
    }

    private void Dump(QualityResult q)
    {
        _out.WriteLine($"{q.Method} grade={q.Grade:F2} {q.Letter} score={q.Score} limiting={q.LimitingMetric}");
        foreach (QualityMetric m in q.Metrics)
        {
            _out.WriteLine($"  {m.Key,-22} {m.Value,10:F3} {m.Unit,-4} grade={m.Grade:F2} applicable={m.Applicable} info={m.Informational} {m.Note}");
        }
    }

    [Fact]
    public void Clean_code128_grades_A()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r.Inflate(4, 4), true, EBarcodeSymbology.Code128, true, findings);
        Dump(q);
        Assert.Equal(EGrade.A, q.Letter);
        Assert.Empty(findings);
    }

    [Fact]
    public void Low_contrast_code128_grades_lower()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100, ink: 150);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r, true, EBarcodeSymbology.Code128, true, findings);
        Dump(q);
        Assert.True(q.Grade <= 1, $"grade {q.Grade}");
        Assert.True(q.Metrics.Single(m => m.Key == "symbol_contrast").Grade <= 1);
        // ISO 规则：Rmin 必须 ≤ 0.5·Rmax，墨淡时该项直接为 F。
        Assert.Equal(0, q.Metrics.Single(m => m.Key == "rmin_rmax").Grade);
    }

    [Fact]
    public void Voids_in_bars_raise_defects()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100, module: 6);
        // 宽条中部墨淡（缺墨但未断开）：反射率出现凹陷，但仍低于全局阈值。
        // 模块宽 6px：分辨率足够定级（< 5px 时缺陷度只作参考，见 Low_resolution_barcode_is_not_graded_on_modulation）。
        for (int x = r.X + 1; x < r.Right - 1; x++)
        {
            bool inWideBar = img[x - 1, r.Y] < 128 && img[x, r.Y] < 128 && img[x + 1, r.Y] < 128;
            if (!inWideBar || x % 4 != 0)
            {
                continue;
            }

            for (int y = r.Y; y < r.Bottom; y++)
            {
                img[x, y] = 100;
                img[x + 1, y] = 100;
            }
        }

        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r, true, EBarcodeSymbology.Code128, false, findings);
        Dump(q);
        QualityMetric defects = q.Metrics.Single(m => m.Key == "defects");
        Assert.True(defects.Value > 0.15, $"defects {defects.Value}");
        Assert.True(q.Grade < 4);
    }

    [Fact]
    public void Missing_quiet_zone_fails()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100);
        LabelFactory.FillRect(img, new ImageRect(r.X - 8, r.Y, 3, r.Height), 20);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r, true, EBarcodeSymbology.Code128, true, findings);
        Dump(q);
        Assert.Contains(findings, f => f.Code == "barcode_quiet_zone");
        Assert.Equal(EGrade.F, q.Letter);
    }

    [Fact]
    public void Undecoded_barcode_is_F()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r, false, EBarcodeSymbology.Unknown, true, findings);
        Assert.Equal(EGrade.F, q.Letter);
        Assert.Contains(findings, f => f.Code == "barcode_not_decoded");
    }

    [Fact]
    public void Horizontal_bars_are_supported()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100);
        GrayImage rotated = ImageOps.Transpose(img);
        var rr = new ImageRect(r.Y, r.X, r.Height, r.Width);
        QualityResult q = new LinearBarcodeGrader().Grade(rotated, rr, true, EBarcodeSymbology.Code128, true, new List<Finding>());
        Dump(q);
        Assert.Equal(EGrade.A, q.Letter);
    }

    [Fact]
    public void Clean_qr_grades_A_with_grid()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawQr(img, "HELLO-QR-12345", 200, 100);
        BarcodeReading reading = new ZxingBarcodeReader().Read(img, EZoneKind.QrCode, default).Single();
        _out.WriteLine(string.Join(" ", reading.Points.Select(p => $"({p.X:F1},{p.Y:F1})")) + " ec=" + reading.ErrorCorrectionLevel + " bounds=" + reading.Bounds);
        var findings = new List<Finding>();
        QualityResult q = new MatrixCodeGrader().Grade(img, r, reading, true, true, findings);
        Dump(q);
        Assert.Contains("网格", q.Method);
        Assert.Equal(EGrade.A, q.Letter);
        Assert.Equal(21 + 4 * ((int)q.Metrics.Single(m => m.Key == "grid_size").Value - 21) / 4, q.Metrics.Single(m => m.Key == "grid_size").Value);
    }

    [Fact]
    public void Damaged_qr_finder_lowers_fixed_pattern_grade()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawQr(img, "HELLO-QR-12345", 200, 100);
        BarcodeReading reading = new ZxingBarcodeReader().Read(img, EZoneKind.QrCode, default).Single();
        // 右上寻像图形的外环打掉两个模块
        LabelFactory.FillRect(img, new ImageRect(r.Right - 6 * 3, r.Y, 12, 6), 235);
        QualityResult q = new MatrixCodeGrader().Grade(img, r, reading, true, true, new List<Finding>());
        Dump(q);
        QualityMetric fpd = q.Metrics.Single(m => m.Key == "fixed_pattern_damage");
        Assert.True(fpd.Value >= 2);
        Assert.True(q.Grade <= 2);
    }

    [Fact]
    public void Low_contrast_qr_lowers_contrast_grade()
    {
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawQr(img, "HELLO-QR-12345", 200, 100, ink: 160);
        BarcodeReading reading = new ZxingBarcodeReader().Read(img, EZoneKind.QrCode, default).Single();
        QualityResult q = new MatrixCodeGrader().Grade(img, r, reading, true, true, new List<Finding>());
        Dump(q);
        Assert.True(q.Metrics.Single(m => m.Key == "symbol_contrast").Grade <= 1);
    }

    [Fact]
    public void Low_resolution_barcode_is_not_graded_on_modulation()
    {
        // 模块宽 < 5px 时调制比/缺陷度/可译码度主要反映采样而非印刷：只作参考，不让良品因相机分辨率被判 NG。
        GrayImage img = LabelFactory.Blank();
        ImageRect r = LabelFactory.DrawCode128(img, "AB12345", 100, 100, module: 3);
        var findings = new List<Finding>();
        QualityResult q = new LinearBarcodeGrader().Grade(img, r, true, EBarcodeSymbology.Code128, false, findings);
        Dump(q);
        Assert.Contains("分辨率不足", q.Method);
        Assert.True(q.Metrics.Single(m => m.Key == "modulation").Informational);
        Assert.True(q.Metrics.Single(m => m.Key == "defects").Informational);
        Assert.Equal(EGrade.A, q.Letter);
    }
}
