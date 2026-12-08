using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Bench;

/// <summary>
/// 极限工况模拟：合成一张标准标签（Code128 + 人读文字 + QR + 两行文字），放到有纹理的背景上，
/// 逐项施加成像退化（倾斜、模糊、噪声、光照不均、曝光、低反差、低分辨率、反光、出框），
/// 每种工况分别检测“良品”和“带缺陷”（纸面墨点、条码白线）两张图，统计：
/// 读码是否正确、分区是否正确、良品上的误报、缺陷是否检出、耗时与各阶段耗时。
/// 用法：dotnet run -c Release [-- 输出.md] [过滤关键字]
/// </summary>
internal static class Program
{
    private const string BarText = "AB12345";
    private const string QrText = "SN-0001";

    private sealed record Condition(string Name, Func<GrayImage, GrayImage> Apply, double LabelInk = 20, int Scale = 2);

    private static async Task<int> Main(string[] args)
    {
        string? output = args.FirstOrDefault(a => a.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
        string? filter = args.FirstOrDefault(a => !a.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
        var engines = new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = new FontRecognizer() };
        var inspector = new LabelInspector(engines);
        var rows = new List<string>();
        var stageTotals = new Dictionary<string, List<double>>();

        // 预热（JIT、读码器初始化），不计时。
        await Run(inspector, Conditions()[0], defects: false);

        foreach (Condition c in Conditions().Where(c => filter == null || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
        {
            (InspectionReport okRep, double okMs) = await Run(inspector, c, defects: false);
            (InspectionReport ngRep, double ngMs) = await Run(inspector, c, defects: true);
            foreach (KeyValuePair<string, double> t in okRep.Timings)
            {
                if (!stageTotals.TryGetValue(t.Key, out List<double>? list))
                {
                    stageTotals[t.Key] = list = new List<double>();
                }

                list.Add(t.Value);
            }

            string bar = ReadOf(okRep, EZoneKind.Barcode1D) == BarText ? "✓" : "✗";
            string qr = ReadOf(okRep, EZoneKind.QrCode) == QrText ? "✓" : "✗";
            int texts = okRep.Zones.Count(z => z.Kind == EZoneKind.Text);
            List<string> falseAlarms = Problems(okRep).Distinct().ToList();
            bool spot = AllFindings(ngRep).Any(f => f.Code is "stray_ink" or "anomaly");
            bool line = AllFindings(ngRep).Any(f => f.Code == "barcode_line_defect")
                || ngRep.Zones.Any(z => z.Kind == EZoneKind.Barcode1D && z.Verdict != EVerdict.Pass);
            string row = $"| {c.Name} | {bar} | {qr} | {texts} | {(okRep.Rotation != 0 ? okRep.Rotation + "° " : "")}{(okRep.Skew != 0 ? okRep.Skew.ToString("+0.0;-0.0") + "°" : "")} | {(falseAlarms.Count == 0 ? "—" : string.Join(", ", falseAlarms.Take(4)))} | {(spot ? "✓" : "✗")} | {(line ? "✓" : "✗")} | {okMs:F0} |";
            rows.Add(row);
            Console.WriteLine(row);
            if (Environment.GetEnvironmentVariable("BENCH_VERBOSE") == "1")
            {
                // 逐区列出非通过项，定位误报来源。
                foreach (ZoneResult z in okRep.Zones.Concat(ngRep.Zones))
                {
                    foreach (Finding f in z.Findings.Where(f => f.Verdict != EVerdict.Pass))
                    {
                        Console.WriteLine($"    {(okRep.Zones.Contains(z) ? "ok" : "ng")} {z.Kind} {z.Rect} read=[{z.Recognition?.Text}] q={z.Quality?.Letter}({z.Quality?.Score:F0}) lim={z.Quality?.LimitingMetric} {f}");
                    }
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("| 工况 | 条码 | QR | 文字区(应为3) | 旋正/纠偏 | 良品误报 | 墨点检出 | 条码白线检出 | 耗时 ms |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
        rows.ForEach(r => sb.AppendLine(r));
        sb.AppendLine();
        sb.AppendLine("| 阶段 | 平均 ms | 最大 ms |");
        sb.AppendLine("|---|---|---|");
        foreach (KeyValuePair<string, List<double>> s in stageTotals)
        {
            sb.AppendLine($"| {s.Key} | {s.Value.Average():F0} | {s.Value.Max():F0} |");
        }

        Console.WriteLine();
        Console.WriteLine(sb.ToString());
        if (output != null)
        {
            File.WriteAllText(output, sb.ToString());
        }

        return 0;
    }

    private static IEnumerable<Finding> AllFindings(InspectionReport r)
    {
        return r.Findings.Concat(r.Zones.SelectMany(z => z.Findings));
    }

    private static IEnumerable<string> Problems(InspectionReport r)
    {
        return AllFindings(r).Where(f => f.Verdict != EVerdict.Pass).Select(f => f.Code);
    }

    private static string? ReadOf(InspectionReport r, EZoneKind kind)
    {
        return r.Zones.FirstOrDefault(z => z.Kind == kind && z.Recognition != null)?.Recognition?.Text;
    }

    private static async Task<(InspectionReport, double)> Run(LabelInspector inspector, Condition c, bool defects)
    {
        GrayImage scene = Scene(c, defects);
        string? dump = Environment.GetEnvironmentVariable("BENCH_DUMP");
        if (dump != null)
        {
            Directory.CreateDirectory(dump);
            string safe = new string(c.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
            using var fs = File.Create(Path.Combine(dump, $"{safe}_{(defects ? "ng" : "ok")}.pgm"));
            byte[] header = Encoding.ASCII.GetBytes($"P5\n{scene.Width} {scene.Height}\n255\n");
            fs.Write(header);
            fs.Write(scene.Pixels);
        }

        var recipe = new InspectionRecipe { Name = c.Name, ImageWidth = scene.Width, ImageHeight = scene.Height, ZoningMode = EZoningMode.Auto };
        var sw = Stopwatch.StartNew();
        InspectionReport rep = await inspector.InspectAsync(new InspectionRequest(scene, recipe));
        double ms = sw.Elapsed.TotalMilliseconds;
        if (Environment.GetEnvironmentVariable("BENCH_VERBOSE") != null)
        {
            // 调试：列出每条非通过发现的说明（BENCH_VERBOSE=1）。
            foreach (Finding f in AllFindings(rep).Where(f => f.Verdict != EVerdict.Pass))
            {
                Console.Error.WriteLine($"[{c.Name} {(defects ? "NG" : "OK")}] {f}");
            }
        }

        return (rep, ms);
    }

    /// <summary>标签（放大 2 倍 + 轻微光学模糊）贴在暗色纹理背景上，再施加工况。</summary>
    private static GrayImage Scene(Condition c, bool defects)
    {
        (GrayImage lab, StandardLayout l) = LabelFactory.Standard(BarText, "LOT-2024", QrText);
        if (defects)
        {
            // 纸面墨点（Line2 右侧空白处）与横穿条码的白线（模拟打印头坏点）。
            LabelFactory.FillRect(lab, new ImageRect(l.Line2.Right + 120, l.Line2.Y + 4, 6, 6), 20);
            LabelFactory.FillRect(lab, new ImageRect(l.Barcode.X, l.Barcode.Y + l.Barcode.Height / 2, l.Barcode.Width, 2), 235);
        }

        if (c.LabelInk > 20)
        {
            Degrade.InkLevel(lab, 235, (byte)c.LabelInk);
        }

        GrayImage up = Degrade.Blur(Degrade.Upscale(lab, c.Scale), 0.8);
        var scene = new GrayImage(up.Width + 600, up.Height + 500);
        var rnd = new Random(11);
        for (int by = 0; by < scene.Height; by += 8)
        {
            for (int bx = 0; bx < scene.Width; bx += 8)
            {
                byte v = (byte)rnd.Next(50, 110);
                for (int y = by; y < Math.Min(scene.Height, by + 8); y++)
                {
                    for (int x = bx; x < Math.Min(scene.Width, bx + 8); x++)
                    {
                        scene[x, y] = (byte)Math.Clamp(v + rnd.Next(-6, 7), 0, 255);
                    }
                }
            }
        }

        for (int y = 0; y < up.Height; y++)
        {
            for (int x = 0; x < up.Width; x++)
            {
                scene[300 + x, 250 + y] = up[x, y];
            }
        }

        return c.Apply(scene);
    }

    private static GrayImage Seq(GrayImage g, params Func<GrayImage, GrayImage>[] steps)
    {
        foreach (Func<GrayImage, GrayImage> s in steps)
        {
            g = s(g);
        }

        return g;
    }

    private static Func<GrayImage, GrayImage> InPlace(Action<GrayImage> a)
    {
        return g =>
        {
            a(g);
            return g;
        };
    }

    private static List<Condition> Conditions()
    {
        var list = new List<Condition> { new("基准", g => g) };
        foreach (double d in new[] { 1.0, 2, 3, 5, 8 })
        {
            list.Add(new($"倾斜 {d}°", g => Degrade.Rotate(g, d)));
        }

        list.Add(new("旋转 90°", g => ImageOps.Rotate90(g)));
        list.Add(new("旋转 270°", g => ImageOps.Rotate90(ImageOps.Rotate90(ImageOps.Rotate90(g)))));
        list.Add(new("旋转 180°", g => ImageOps.Rotate90(ImageOps.Rotate90(g))));
        foreach (double s in new[] { 1.0, 2, 3 })
        {
            list.Add(new($"模糊 σ{s}", g => Degrade.Blur(g, s)));
        }

        foreach (double n in new[] { 8.0, 16, 25 })
        {
            list.Add(new($"噪声 σ{n}", InPlace(g => Degrade.Noise(g, n, 5))));
        }

        foreach (double r in new[] { 0.7, 0.5, 0.3 })
        {
            list.Add(new($"光照梯度 右侧×{r}", InPlace(g => Degrade.Ramp(g, r))));
        }

        list.Add(new("暗角 ×0.5", InPlace(g => Degrade.Vignette(g, 0.5))));
        foreach (double e in new[] { 0.6, 0.35, 0.2 })
        {
            list.Add(new($"欠曝 ×{e}", InPlace(g => Degrade.Gain(g, e))));
        }

        list.Add(new("过曝 ×1.4", InPlace(g => Degrade.Gain(g, 1.4))));
        list.Add(new("过曝 ×1.4+40", InPlace(g => Degrade.Gain(g, 1.4, 40))));
        foreach (int ink in new[] { 90, 130, 170 })
        {
            list.Add(new($"墨淡 墨迹灰度{ink}", g => g, LabelInk: ink));
        }

        foreach (double f in new[] { 0.75, 0.5, 0.35 })
        {
            list.Add(new($"低分辨率 ×{f}", g => Degrade.Downscale(g, f)));
        }

        list.Add(new("反光 遮QR一角", InPlace(g => Degrade.Glare(g, 300 + 1300, 250 + 140, 120, 80))));
        list.Add(new("反光 遮文字", InPlace(g => Degrade.Glare(g, 300 + 500, 250 + 620, 260, 60))));
        list.Add(new("出框 右侧 10%", g => Crop(g, 0, 0, g.Width - 300 - 180 * 2 / 2, g.Height)));
        list.Add(new("充满视野（无背景）", g => Crop(g, 300, 250, 1800, 1200)));
        list.Add(new("组合 倾斜2°+模糊1+噪声12+光照0.6", g => Seq(g, x => Degrade.Rotate(x, 2), x => Degrade.Blur(x, 1), InPlace(x => Degrade.Ramp(x, 0.6)), InPlace(x => Degrade.Noise(x, 12, 9)))));
        list.Add(new("组合 欠曝0.4+噪声16", g => Seq(g, InPlace(x => Degrade.Gain(x, 0.4)), InPlace(x => Degrade.Noise(x, 16, 3)))));
        list.Add(new("组合 低分辨率0.5+模糊1+墨淡130", g => Degrade.Blur(Degrade.Downscale(g, 0.5), 1), LabelInk: 130));
        return list;
    }

    private static GrayImage Crop(GrayImage g, int x, int y, int w, int h)
    {
        return g.Crop(new ImageRect(x, y, w, h));
    }
}
