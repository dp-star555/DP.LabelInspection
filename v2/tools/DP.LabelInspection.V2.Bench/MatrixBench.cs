using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;
using ZXing;
using ZXing.Common;

namespace DP.LabelInspection.V2.Bench;

/// <summary>
/// 二维码（QR / DataMatrix）极限工况：良品在各种成像退化下的读码率、误判 NG；
/// 打印缺陷（横向压缩、局部污损、白线、缺墨、洇墨、墨淡）能否被等级或判定反映出来。
/// </summary>
internal static class MatrixBench
{
    private const byte Paper = 232;
    private const byte Ink = 28;

    internal sealed record Sample(string Name, EZoneKind Kind, string Text, int Module);

    internal enum EPrint { None, Compress, Smudge, WhiteLine, Dropout, Bleed, Faded }

    internal static Sample[] Samples()
    {
        return new[]
        {
            // 版本 1（21×21，没有校正图形）与版本 3（29×29，有校正图形）各一：透视下两者表现不同。
            new Sample("QR v1 M=5", EZoneKind.QrCode, "SN-0001-ABCDEFG-2026", 5),
            new Sample("QR v3 M=3", EZoneKind.QrCode, "SN:0001-ABCDEFG;LOT:20261208;PN:88-1024", 3),
            new Sample("DM M=5", EZoneKind.DataMatrix, "LOT2026120800123", 5),
            new Sample("DM M=3", EZoneKind.DataMatrix, "LOT2026120800123", 3),
        };
    }

    private static string Name(EPrint p)
    {
        return p switch
        {
            EPrint.Compress => "横向压缩 15%",
            EPrint.Smudge => "局部污损",
            EPrint.WhiteLine => "打印头白线",
            EPrint.Dropout => "随机缺墨 8%",
            EPrint.Bleed => "洇墨 +40%",
            EPrint.Faded => "墨淡（墨 160）",
            _ => "良品",
        };
    }

    private static BitMatrix Encode(Sample s)
    {
        if (s.Kind == EZoneKind.QrCode)
        {
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0, [EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M };
            return new ZXing.QrCode.QRCodeWriter().encode(s.Text, BarcodeFormat.QR_CODE, 0, 0, hints);
        }

        return new ZXing.Datamatrix.DataMatrixWriter().encode(s.Text, BarcodeFormat.DATA_MATRIX, 0, 0,
            new Dictionary<EncodeHintType, object> { [EncodeHintType.DATA_MATRIX_SHAPE] = ZXing.Datamatrix.Encoder.SymbolShapeHint.FORCE_SQUARE });
    }

    /// <summary>按模块画码（模块可横向缩放、外扩），再施加打印缺陷。</summary>
    internal static (GrayImage img, ImageRect rect) Render(Sample s, EPrint p)
    {
        BitMatrix m = Encode(s);
        double mx = p == EPrint.Compress ? s.Module * 0.85 : s.Module;
        double my = s.Module;
        double grow = p == EPrint.Bleed ? 0.4 * s.Module / 2 : 0;
        int qz = 8 * s.Module;
        int w = (int)Math.Ceiling(m.Width * mx) + 2 * qz;
        int h = (int)Math.Ceiling(m.Height * my) + 2 * qz;
        var img = new GrayImage(w, h);
        Array.Fill(img.Pixels, Paper);
        byte ink = p == EPrint.Faded ? (byte)160 : Ink;
        var rnd = new Random(17);
        for (int r = 0; r < m.Height; r++)
        {
            for (int c = 0; c < m.Width; c++)
            {
                if (!m[c, r])
                {
                    continue;
                }

                byte v = ink;
                if (p == EPrint.Dropout && rnd.NextDouble() < 0.08)
                {
                    v = 170;
                }

                Fill(img, qz + c * mx - grow, qz + r * my - grow, mx + 2 * grow, my + 2 * grow, v);
            }
        }

        double sw = m.Width * mx;
        double sh = m.Height * my;
        if (p == EPrint.Smudge)
        {
            // 一块墨污盖住约 6% 面积（不在定位图形上）。
            Fill(img, qz + sw * 0.55, qz + sh * 0.55, sw * 0.25, sh * 0.25, Ink);
        }
        else if (p == EPrint.WhiteLine)
        {
            // 热敏打印头断针：一条竖向白线贯穿整码，宽 0.6 模块。
            Fill(img, qz + sw * 0.47, qz - 2, s.Module * 0.6, sh + 4, Paper);
        }

        return (img, new ImageRect(qz, qz, (int)Math.Ceiling(sw), (int)Math.Ceiling(sh)));
    }

    private static void Fill(GrayImage img, double x, double y, double w, double h, byte v)
    {
        for (int yy = (int)Math.Floor(y); yy < (int)Math.Ceiling(y + h); yy++)
        {
            for (int xx = (int)Math.Floor(x); xx < (int)Math.Ceiling(x + w); xx++)
            {
                if (xx < 0 || yy < 0 || xx >= img.Width || yy >= img.Height)
                {
                    continue;
                }

                // 部分覆盖的像素按覆盖比例混合（抗锯齿）。
                double cx = Math.Min(xx + 1, x + w) - Math.Max(xx, x);
                double cy = Math.Min(yy + 1, y + h) - Math.Max(yy, y);
                double a = Math.Clamp(cx, 0, 1) * Math.Clamp(cy, 0, 1);
                img[xx, yy] = (byte)Math.Round(img[xx, yy] * (1 - a) + v * a);
            }
        }
    }

    public static async Task RunAsync(StringBuilder sb, IReadOnlyList<(string Name, Func<GrayImage, GrayImage> Apply)> conditions)
    {
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        sb.AppendLine("## 4. 二维码（QR / DataMatrix）");
        sb.AppendLine();
        sb.AppendLine($"码样本：{string.Join("、", Samples().Select(s => s.Name))}（M = 模块像素）。要求等级 C。");
        sb.AppendLine("良品：读码率、判 NG 数（成像退化下良品判 NG 是误判）、平均等级。打印缺陷：判 NG 或等级 ≤ C 或读不出都算“反映出来”；括号里是最常见的最差项。");
        sb.AppendLine();
        var prints = Enum.GetValues<EPrint>().Where(p => p != EPrint.None).ToArray();
        sb.AppendLine("| 工况 | 良品读码 | 良品判 NG | 良品平均等级 | " + string.Join(" | ", prints.Select(Name)) + " | 明细 |");
        sb.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", 5 + prints.Length)));
        foreach ((string cname, Func<GrayImage, GrayImage> apply) in conditions)
        {
            int read = 0;
            int ng = 0;
            var grades = new List<double>();
            var notes = new List<string>();
            var cells = new List<string>();
            var samples = Samples();
            foreach (Sample s in samples)
            {
                (GrayImage raw, ImageRect rect) = Render(s, EPrint.None);
                ZoneResult z = await Inspect(inspector, apply(raw.Clone()), raw, rect, s.Kind);
                bool ok = !z.Findings.Any(f => f.Code is "code_unreadable" or "code_not_decoded");
                read += ok ? 1 : 0;
                grades.Add(z.Quality?.Grade ?? 0);
                if (z.Verdict == EVerdict.Fail)
                {
                    ng++;
                    notes.Add($"良品 {s.Name} NG（{Limiting(z)}）");
                }
            }

            foreach (EPrint p in prints)
            {
                int hit = 0;
                var lim = new List<string>();
                foreach (Sample s in samples)
                {
                    (GrayImage raw, ImageRect rect) = Render(s, p);
                    ZoneResult z = await Inspect(inspector, apply(raw.Clone()), raw, rect, s.Kind);
                    bool unread = z.Findings.Any(f => f.Code is "code_unreadable" or "code_not_decoded");
                    if (z.Verdict == EVerdict.Fail || unread || (z.Quality != null && z.Quality.Grade < 2.5))
                    {
                        hit++;
                        lim.Add(unread ? "读不出" : Limiting(z));
                    }
                    else
                    {
                        notes.Add($"{Name(p)}漏 {s.Name}（{z.Quality?.Letter} {Limiting(z)}）");
                    }
                }

                string top = lim.GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
                cells.Add($"{hit}/{samples.Length}{(top.Length > 0 ? $"（{top}）" : "")}");
            }

            string row = $"| {cname} | {read}/{samples.Length} | {ng}/{samples.Length} | {grades.Average():F1} | {string.Join(" | ", cells)} | {string.Join("；", notes.Take(4))}{(notes.Count > 4 ? $" 等 {notes.Count} 项" : "")} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    private static string Limiting(ZoneResult z)
    {
        string? key = z.Quality?.LimitingMetric;
        return key == null ? "-" : z.Quality!.Metrics.FirstOrDefault(m => m.Key == key)?.Name ?? key;
    }

    private static async Task<ZoneResult> Inspect(LabelInspector inspector, GrayImage img, GrayImage raw, ImageRect rect, EZoneKind kind)
    {
        // 退化可能缩放图像：码框按比例换算。
        double fx = img.Width / (double)raw.Width;
        double fy = img.Height / (double)raw.Height;
        var r = new ImageRect((int)(rect.X * fx), (int)(rect.Y * fy), (int)(rect.Width * fx), (int)(rect.Height * fy));
        int pad = Math.Max(6, r.Width / 8);
        var recipe = new InspectionRecipe { Name = "2d", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "m", Name = "二维码", Kind = kind, Rect = r.Inflate(pad, pad).ClampTo(img.Width, img.Height) };
        recipe.Zones.Add(zone);
        InspectionReport rep = await inspector.InspectAsync(new InspectionRequest(img, recipe));
        if (Environment.GetEnvironmentVariable("BENCH_VERBOSE2") is string v && v == "1")
        {
            ZoneResult zz = rep.Zones.Single(x => x.ZoneId == "m");
            Console.WriteLine($"   {kind} {zz.Verdict} q={zz.Quality?.Letter}/{zz.Quality?.Grade:F2} {string.Join(" ", zz.Quality?.Metrics.Select(m => $"{m.Key}={m.Value:F2}/{m.Grade:F1}") ?? Array.Empty<string>())} | {string.Join("; ", zz.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => f.Code))}");
        }

        return rep.Zones.Single(x => x.ZoneId == "m");
    }
}
