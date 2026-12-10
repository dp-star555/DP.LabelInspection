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
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Trends;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Tests.TestSupport;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace DP.LabelInspection.V2.Bench;

/// <summary>
/// 打印质量新功能的极限工况基准（dotnet run -c Release -- --quality [输出.md]）：
/// 1. 逐字缺陷：真实字体（等宽/比例/粗体/中文）× 字号 × 成像退化，良品误报与粘连/断笔/漏印/多印检出；
/// 2. 一维码横向压缩：码制 × 模块宽 × 压缩比 × 成像退化，压缩量测量误差、误报、检出、读不出时的原因说明；
/// 3. 趋势预警：稳定但有噪声的序列误报，渐变/突变下滑的提前量；再用真实流水线跑一段墨色渐淡的序列。
/// </summary>
internal static class QualityBench
{
    private const byte Paper = 232;
    private const byte Ink = 28;

    internal sealed record Cond(string Name, Func<GrayImage, GrayImage> Apply);

    private static Cond[] Conditions()
    {
        return new[]
        {
            new Cond("清晰", g => g),
            new Cond("模糊 σ1", g => Degrade.Blur(g, 1.0)),
            new Cond("模糊 σ2", g => Degrade.Blur(g, 2.0)),
            new Cond("噪声 σ12", g => { Degrade.Noise(g, 12, 5); return g; }),
            new Cond("噪声 σ25", g => { Degrade.Noise(g, 25, 6); return g; }),
            new Cond("低反差 墨 150", g => { Degrade.InkLevel(g, Paper, 150); return g; }),
            new Cond("过曝 ×1.4+40", g => { Degrade.Gain(g, 1.4, 40); return g; }),
            new Cond("欠曝 ×0.45", g => { Degrade.Gain(g, 0.45); return g; }),
            new Cond("倾斜 3°", g => Degrade.Rotate(g, 3)),
            new Cond("低分辨率 ×0.6", g => Degrade.Downscale(g, 0.6)),
            new Cond("光照梯度 ×0.5", g => { Degrade.Ramp(g, 0.5); return g; }),
            new Cond("模糊σ1.5+噪声σ12", g => { GrayImage b = Degrade.Blur(g, 1.5); Degrade.Noise(b, 12, 7); return b; }),
            new Cond("运动模糊 横向 5px", g => Degrade.MotionBlur(g, 5)),
            new Cond("JPEG 质量 30", g => Degrade.Jpeg(g, 30)),
            new Cond("透视 梯形 8%", g => Degrade.Keystone(g, 0.08)),
            new Cond("洇墨 +1px", g => Degrade.Bleed(g, 1)),
            new Cond("墨淡变细 -1px", g => Degrade.Thin(g, 1)),
            new Cond("背景麻点", g => { Degrade.Speckle(g, 40, 110, 9); return g; }),
            new Cond("综合：欠曝+噪声+JPEG+倾斜2°", g => { Degrade.Gain(g, 0.6); Degrade.Noise(g, 10, 11); return Degrade.Jpeg(Degrade.Rotate(g, 2), 50); }),
        };
    }

    public static async Task<int> RunAsync(string? output)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 打印质量新功能极限工况基准（tools/DP.LabelInspection.V2.Bench --quality）");
        sb.AppendLine();
        var sw = Stopwatch.StartNew();
        // BENCH_PART=chars|codes|matrix|trend|dims|scenario 只跑一部分（调试用）。
        string part = Environment.GetEnvironmentVariable("BENCH_PART") ?? "all";
        if (part is "all" or "chars")
        {
            await CharactersAsync(sb);
            Console.WriteLine($"逐字 {sw.Elapsed.TotalSeconds:F0}s");
        }

        if (part is "all" or "codes")
        {
            await BarcodesAsync(sb);
            Console.WriteLine($"条码 {sw.Elapsed.TotalSeconds:F0}s");
        }

        if (part is "all" or "trend")
        {
            Trends(sb);
            await TrendPipelineAsync(sb);
            Console.WriteLine($"趋势 {sw.Elapsed.TotalSeconds:F0}s");
        }

        if (part is "all" or "matrix")
        {
            await MatrixBench.RunAsync(sb, Conditions().Select(c => (c.Name, c.Apply)).ToList());
            Console.WriteLine($"二维码 {sw.Elapsed.TotalSeconds:F0}s");
        }

        if (part is "all" or "dims")
        {
            await DimensionBench.RunAsync(sb, Conditions().Select(c => (c.Name, c.Apply)).ToList());
            Console.WriteLine($"字符维度 {sw.Elapsed.TotalSeconds:F0}s");
        }

        if (part is "all" or "scenario")
        {
            await ScenarioBench.RunAsync(sb, Conditions().Select(c => (c.Name, c.Apply)).ToList());
            Console.WriteLine($"识别×质量 {sw.Elapsed.TotalSeconds:F0}s");
        }

        Console.WriteLine(sb.ToString());
        if (output != null)
        {
            File.WriteAllText(output, sb.ToString());
        }

        return 0;
    }

    // ======================= 1. 逐字缺陷 =======================

    private enum EDefect
    {
        None,
        Touching,
        Broken,
        Missing,
        Extra,
    }

    private sealed record TextSample(string Text, string Family, float Size, bool Bold = false, float DotFill = 1);

    /// <summary>喷码点阵字（5×7），用 BitmapFont 的字形逐点画圆。</summary>
    private const string Dot = "点阵";

    private static TextSample[] TextSamples()
    {
        return new[]
        {
            new TextSample("LOT2024-1208A", "DejaVu Sans Mono", 40),
            new TextSample("SN:A1B2C3D4E5", "Liberation Sans", 40),
            new TextSample("P/N 7731-0042", "DejaVu Serif", 40, Bold: true),
            new TextSample("批次号20241208", "WenQuanYi Zen Hei", 40),
            new TextSample("QTY 500PCS 08", "Liberation Sans", 22),
            new TextSample("MFG 2026-12-08", "DejaVu Sans Mono", 22, Bold: true),
            new TextSample("LOT 20261208", Dot, 35, DotFill: 1.15f),
            new TextSample("EXP 2027-06-30", Dot, 35, DotFill: 0.75f),
        };
    }

    private static SKTypeface Typeface(string family, bool bold)
    {
        SKTypeface? tf = SKFontManager.Default.MatchFamily(family, bold ? SKFontStyle.Bold : SKFontStyle.Normal);
        if (tf == null && family.Contains("WenQuanYi"))
        {
            tf = SKFontManager.Default.MatchCharacter('批');
        }

        return tf ?? SKTypeface.Default;
    }

    /// <summary>画一行字（逐字定位，便于在指定字上制造缺陷），返回标签图、文字外接框、期望文字。</summary>
    private static (GrayImage img, ImageRect text, string expected) RenderText(TextSample s, EDefect defect)
    {
        using SKTypeface tf = Typeface(s.Family, s.Bold);
        using var ink = new SKPaint { Color = new SKColor(Ink, Ink, Ink), IsAntialias = true, Typeface = tf, TextSize = s.Size };
        string[] chars = Elements(s.Text);
        bool dots = s.Family == Dot;
        float pitch = s.Size / 7f;
        var origins = new List<float>();
        float x = 0;
        foreach (string c in chars)
        {
            origins.Add(x);
            x += dots ? (c == " " ? 4 : 6) * pitch : ink.MeasureText(c);
        }

        int margin = (int)(s.Size * 1.2);
        int w = (int)Math.Ceiling(x) + 2 * margin;
        int h = (int)(s.Size * 3);
        float baseline = h / 2f + s.Size * 0.35f;
        var info = new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque);
        using var bmp = new SKBitmap(info);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(Paper, Paper, Paper));
        using var paper = new SKPaint { Color = new SKColor(Paper, Paper, Paper), IsAntialias = false };

        // 选缺陷所在的字：取中间位置、外形合适的字。
        int target = PickTarget(chars, defect);
        var boxes = new List<SKRect>();
        for (int i = 0; i < chars.Length; i++)
        {
            var b = new SKRect();
            if (dots)
            {
                b = chars[i] == " " ? new SKRect(0, 0, 0, 0) : new SKRect(0, -7 * pitch, 5 * pitch, 0);
            }
            else
            {
                ink.MeasureText(chars[i], ref b);
            }

            b.Offset(margin + origins[i], baseline);
            boxes.Add(b);
            if (defect == EDefect.Missing && i == target)
            {
                continue;
            }

            if (dots)
            {
                // 喷码点阵：5×7 点，点径 = 点距 × DotFill（≥1 时相邻点连成笔画，&lt;1 时是分离的点）。
                if (chars[i] != " ")
                {
                    string[] g = BitmapFont.Glyphs[chars[i][0]];
                    for (int r = 0; r < 7; r++)
                    {
                        for (int c = 0; c < 5; c++)
                        {
                            if (g[r][c] == '#')
                            {
                                canvas.DrawCircle(margin + origins[i] + (c + 0.5f) * pitch, baseline - (7 - r - 0.5f) * pitch, pitch * s.DotFill / 2, ink);
                            }
                        }
                    }
                }

                continue;
            }

            canvas.DrawText(chars[i], margin + origins[i], baseline, ink);
        }

        float stroke = Math.Max(2, s.Size * 0.09f);
        switch (defect)
        {
            case EDefect.Touching:
            {
                // 相邻两字之间横向连一道墨（洇墨/打印头拖墨）。
                // 在已绘制的位图上找这一行两字真实的墨迹边缘再连（衬线字的外接框边上往往没有墨，只连框会连不上）。
                SKRect a = boxes[target];
                SKRect b = boxes[target + 1];
                canvas.Flush();
                float best = float.MaxValue;
                (float y, float l, float r) bridge = (0, 0, 0);
                for (int yy = (int)Math.Max(a.Top, b.Top) + 2; yy < (int)Math.Min(a.Bottom, b.Bottom) - 2; yy++)
                {
                    int la = -1;
                    for (int xx = (int)a.Right + 1; xx >= (int)a.Left; xx--)
                    {
                        if (xx < bmp.Width && bmp.GetPixel(xx, yy).Red < (Ink + Paper) / 2)
                        {
                            la = xx;
                            break;
                        }
                    }

                    int lb = -1;
                    for (int xx = Math.Max((int)b.Left - 1, la + 1); xx <= (int)b.Right; xx++)
                    {
                        if (bmp.GetPixel(xx, yy).Red < (Ink + Paper) / 2)
                        {
                            lb = xx;
                            break;
                        }
                    }

                    // 取两字墨迹最近、且靠近字高中部的一行。
                    if (la >= 0 && lb > la)
                    {
                        float score = lb - la + 0.3f * Math.Abs(yy - (a.MidY + b.MidY) / 2);
                        if (score < best)
                        {
                            best = score;
                            bridge = (yy, la, lb);
                        }
                    }
                }

                canvas.DrawRect(new SKRect(bridge.l - 1, bridge.y - stroke / 2, bridge.r + 1, bridge.y + stroke / 2), ink);
                break;
            }

            case EDefect.Broken:
            {
                // 竖向白线穿过字的中间（打印头断针），字左右断开。
                SKRect a = boxes[target];
                float gap = Math.Max(3, s.Size * 0.12f);
                canvas.DrawRect(new SKRect(a.MidX - gap / 2, a.Top - 2, a.MidX + gap / 2, a.Bottom + 2), paper);
                break;
            }

            case EDefect.Extra:
            {
                // 行尾外多出一块墨（飞墨、多印），大小接近一个笔画团。
                SKRect last = boxes[^1];
                float r = s.Size * 0.18f;
                canvas.DrawCircle(last.Right + s.Size * 0.6f, last.MidY, r, ink);
                break;
            }
        }

        canvas.Flush();
        var img = new GrayImage(w, h);
        for (int yy = 0; yy < h; yy++)
        {
            for (int xx = 0; xx < w; xx++)
            {
                img[xx, yy] = bmp.GetPixel(xx, yy).Red;
            }
        }

        float left = boxes.Min(b => b.Left);
        float right = Math.Max(boxes.Max(b => b.Right), defect == EDefect.Extra ? boxes[^1].Right + s.Size : 0);
        float top = boxes.Min(b => b.Top);
        float bottom = boxes.Max(b => b.Bottom);
        var rect = ImageRect.FromBounds((int)left, (int)top, (int)Math.Ceiling(right), (int)Math.Ceiling(bottom));
        return (img, rect, string.Concat(chars).Replace(" ", ""));
    }

    private static string[] Elements(string text)
    {
        var list = new List<string>();
        System.Globalization.TextElementEnumerator en = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (en.MoveNext())
        {
            list.Add(en.GetTextElement());
        }

        return list.ToArray();
    }

    private static int PickTarget(string[] chars, EDefect defect)
    {
        int mid = chars.Length / 2;
        IEnumerable<int> order = Enumerable.Range(0, chars.Length).OrderBy(i => Math.Abs(i - mid));
        foreach (int i in order)
        {
            string c = chars[i];
            bool letter = c.Length == 1 && char.IsLetterOrDigit(c[0]) && c[0] < 128;
            switch (defect)
            {
                case EDefect.Touching when letter && i + 1 < chars.Length && chars[i + 1].Length == 1 && char.IsLetterOrDigit(chars[i + 1][0]) && chars[i + 1][0] < 128:
                    return i;
                case EDefect.Broken when letter && "0OQDUHNMW8BAV".Contains(c[0]):
                    return i;
                case EDefect.Missing when letter && i > 0 && i < chars.Length - 1:
                    return i;
                case EDefect.Extra:
                case EDefect.None:
                    return i;
            }
        }

        return mid;
    }

    private static async Task CharactersAsync(StringBuilder sb)
    {
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        TextSample[] samples = TextSamples();
        sb.AppendLine("## 1. 逐字缺陷（字符身份 = 固定期望值，粘连/断笔/漏印判 NG）");
        sb.AppendLine();
        sb.AppendLine($"字体样本 {samples.Length} 个：" + string.Join("；", samples.Select(s => $"{s.Family}{(s.Bold ? " 粗" : "")} {s.Size}px “{s.Text}”")) + "。");
        sb.AppendLine("每格为 命中/样本数。良品误报 = 良品上判出粘连/断笔/漏印（NG 级）或报多印；良品转复核 = 只有复核级的结构提示（例如连接处只有浅灰的“假粘连”）；粘连/断笔/漏印要 NG 级才算检出；逐字<B = 良品上等级低于 B 的字占比。检出要求报出对应类型。");
        sb.AppendLine();
        sb.AppendLine("| 工况 | 良品误报 | 良品判 NG | 良品转复核 | 逐字<B | 粘连 | 断笔 | 漏印 | 多印 | 误报/漏检明细 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (Cond c in Conditions())
        {
            int n = samples.Length;
            int goodFp = 0;
            int goodNg = 0;
            int goodReview = 0;
            int charsTotal = 0;
            int charsLow = 0;
            var hit = new Dictionary<EDefect, int> { [EDefect.Touching] = 0, [EDefect.Broken] = 0, [EDefect.Missing] = 0, [EDefect.Extra] = 0 };
            var notes = new List<string>();
            foreach (TextSample s in samples)
            {
                foreach (EDefect d in new[] { EDefect.None, EDefect.Touching, EDefect.Broken, EDefect.Missing, EDefect.Extra })
                {
                    (GrayImage raw, ImageRect rect, string expected) = RenderText(s, d);
                    GrayImage img = c.Apply(raw.Clone());
                    ImageRect zoneRect = ScaleRect(rect, raw, img).Inflate((int)(s.Size * 0.5), (int)(s.Size * 0.6)).ClampTo(img.Width, img.Height);
                    var recipe = new InspectionRecipe { Name = "chars", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
                    var zone = new Zone { Id = "t", Name = "文字", Kind = EZoneKind.Text, Rect = zoneRect, Tasks = EZoneTasks.Grade };
                    zone.Options.MultiLine = false;
                    zone.Content.Expected = expected;
                    recipe.Zones.Add(zone);
                    InspectionReport r = await inspector.InspectAsync(new InspectionRequest(img, recipe));
                    ZoneResult z = r.Zones.Single(x => x.ZoneId == "t");
                    // 粘连/断笔/漏印要判 NG 才算报出（复核级的只算“转复核”）；多印本来就是复核级。
                    var codes = z.Findings.Where(f => (f.Code is "text_touching" or "text_broken" or "text_missing_char" && f.Verdict == EVerdict.Fail) || f.Code == "text_extra_mark").Select(f => f.Code).ToList();
                    bool reviewOnly = codes.Count == 0 && z.Findings.Any(f => f.Code is "text_touching" or "text_broken" or "text_missing_char");
                    string tag = $"{Short(s)}";
                    string? verbose = Environment.GetEnvironmentVariable("BENCH_VERBOSE");
                    if (verbose != null && c.Name.StartsWith(Environment.GetEnvironmentVariable("BENCH_COND") ?? "清晰") && (verbose == "1" || s.Text.Contains(verbose)))
                    {
                        if (Environment.GetEnvironmentVariable("BENCH_DUMP") is string dump)
                        {
                            Directory.CreateDirectory(dump);
                            using var fs = File.Create(Path.Combine(dump, $"{d}.pgm"));
                            byte[] head = Encoding.ASCII.GetBytes($"P5 {img.Width} {img.Height} 255\n");
                            fs.Write(head);
                            for (int yy = 0; yy < img.Height; yy++)
                            {
                                for (int xx = 0; xx < img.Width; xx++)
                                {
                                    fs.WriteByte(img[xx, yy]);
                                }
                            }
                        }

                        Console.WriteLine($"  [{c.Name}] {tag} {d} {z.Verdict} q={z.Quality?.Letter} lim={z.Quality?.LimitingMetric} sharp={z.Quality?.Metrics.FirstOrDefault(m => m.Key == "edge_sharpness")?.Value:F3}/{z.Quality?.Metrics.FirstOrDefault(m => m.Key == "edge_sharpness")?.Grade:F1} chars={z.Characters.Count}: {string.Join(" ", z.Characters.Select(ch => $"{ch.Char}{ch.Rect.X}:{ch.Rect.Width}x{ch.Rect.Height}{(ch.Defect != ECharDefect.None ? "!" + ch.Defect : "")}"))}");
                        foreach (Finding f in z.Findings.Where(f => f.Verdict != EVerdict.Pass))
                        {
                            Console.WriteLine("      " + f);
                        }
                    }
                    if (d == EDefect.None)
                    {
                        charsTotal += z.Characters.Count;
                        charsLow += z.Characters.Count(ch => ch.Grade < 2.5);
                        if (reviewOnly)
                        {
                            goodReview++;
                        }

                        if (codes.Count > 0)
                        {
                            goodFp++;
                            notes.Add($"良品 {tag}: {string.Join(",", codes.Distinct())}");
                        }

                        if (z.Verdict == EVerdict.Fail)
                        {
                            goodNg++;
                            if (codes.Count == 0)
                            {
                                notes.Add($"良品 {tag} NG: {string.Join(",", z.Findings.Where(f => f.Verdict == EVerdict.Fail).Select(f => f.Code).Distinct())}");
                            }
                        }

                        continue;
                    }

                    string want = d switch
                    {
                        EDefect.Touching => "text_touching",
                        EDefect.Broken => "text_broken",
                        EDefect.Missing => "text_missing_char",
                        _ => "text_extra_mark",
                    };
                    if (codes.Contains(want))
                    {
                        hit[d]++;
                    }
                    else
                    {
                        notes.Add($"{Name(d)}漏 {tag}: {(codes.Count == 0 ? "无" : string.Join(",", codes.Distinct()))}");
                    }
                }
            }

            string row = $"| {c.Name} | {goodFp}/{n} | {goodNg}/{n} | {goodReview}/{n} | {(charsTotal == 0 ? "-" : ((double)charsLow / charsTotal).ToString("P0"))} | {hit[EDefect.Touching]}/{n} | {hit[EDefect.Broken]}/{n} | {hit[EDefect.Missing]}/{n} | {hit[EDefect.Extra]}/{n} | {string.Join("；", notes.Take(6))}{(notes.Count > 6 ? $" 等 {notes.Count} 项" : "")} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    private static string Short(TextSample s)
    {
        return s.Family == Dot ? $"{s.Text}@点阵{(s.DotFill >= 1 ? "连点" : "分离点")}" : $"{s.Text}@{s.Size:F0}";
    }

    private static string Name(EDefect d)
    {
        return d switch
        {
            EDefect.Touching => "粘连",
            EDefect.Broken => "断笔",
            EDefect.Missing => "漏印",
            EDefect.Extra => "多印",
            _ => "",
        };
    }

    /// <summary>退化改变了图像尺寸（缩小）时按比例换算区域。</summary>
    internal static ImageRect ScaleRect(ImageRect r, GrayImage before, GrayImage after)
    {
        if (before.Width == after.Width && before.Height == after.Height)
        {
            return r;
        }

        double fx = after.Width / (double)before.Width;
        double fy = after.Height / (double)before.Height;
        return ImageRect.FromBounds((int)(r.X * fx), (int)(r.Y * fy), (int)Math.Ceiling(r.Right * fx), (int)Math.Ceiling(r.Bottom * fy));
    }

    // ======================= 2. 一维码横向压缩 =======================

    internal sealed record CodeSample(string Name, BarcodeFormat Format, string Text, double Module);

    internal static CodeSample[] CodeSamples()
    {
        return new[]
        {
            new CodeSample("Code128 X=3", BarcodeFormat.CODE_128, "AB12345678", 3),
            new CodeSample("Code128 X=2", BarcodeFormat.CODE_128, "AB12345678", 2),
            new CodeSample("EAN-13 X=3", BarcodeFormat.EAN_13, "6901234567892", 3),
            new CodeSample("Code39 X=2.5", BarcodeFormat.CODE_39, "LOT2024A", 2.5),
        };
    }

    private static readonly double[] Ratios = { 1.0, 0.97, 0.95, 0.92, 0.88, 0.80, 0.65, 0.45 };

    /// <summary>按非整数模块宽画一维码（覆盖率灰度过渡），横向压缩比 ratio。</summary>
    internal static (GrayImage img, ImageRect rect) RenderCode(CodeSample s, double ratio, double scale = 1)
    {
        BitMatrix m = new MultiFormatWriter().encode(s.Text, s.Format, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });
        double module = s.Module * ratio * scale;
        int height = (int)Math.Round(90 * scale);
        int widthPx = (int)Math.Ceiling(m.Width * module);
        int margin = (int)Math.Round(14 * s.Module * scale);
        var img = new GrayImage(widthPx + 2 * margin, height + 2 * margin);
        Array.Fill(img.Pixels, Paper);
        for (int px = 0; px < widthPx; px++)
        {
            double a = px / module;
            double b = (px + 1) / module;
            double cover = 0;
            for (int c = (int)Math.Floor(a); c < Math.Min(m.Width, (int)Math.Ceiling(b)); c++)
            {
                if (m[c, 0])
                {
                    cover += Math.Min(b, c + 1) - Math.Max(a, c);
                }
            }

            cover = Math.Clamp(cover / (b - a), 0, 1);
            byte v = (byte)Math.Round(Paper - cover * (Paper - Ink));
            for (int dy = 0; dy < height; dy++)
            {
                img[margin + px, margin + dy] = v;
            }
        }

        return (img, new ImageRect(margin, margin, widthPx, height));
    }

    private static async Task<InspectionReport> InspectCode(LabelInspector inspector, GrayImage img, ImageRect rect, double? reference)
    {
        var recipe = new InspectionRecipe { Name = "code", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = rect.Inflate(rect.Width / 12 + 6, 8).ClampTo(img.Width, img.Height) };
        zone.Options.BarcodeReferenceAspect = reference;
        recipe.Zones.Add(zone);
        return await inspector.InspectAsync(new InspectionRequest(img, recipe));
    }

    private static async Task BarcodesAsync(StringBuilder sb)
    {
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        sb.AppendLine("## 2. 一维码横向压缩（标准宽高比在清晰、未压缩的良品上采集）");
        sb.AppendLine();
        sb.AppendLine($"码样本：{string.Join("、", CodeSamples().Select(c => c.Name))}；压缩比 {string.Join(" / ", Ratios.Select(r => r.ToString("0.00")))}。");
        sb.AppendLine("误报 = 压缩 ≤3% 时报 barcode_compressed 或 barcode_stretched；8% 降级 = 压缩 8% 时横向尺寸偏差指标低于 A（不要求判 NG）；检出 = 压缩 ≥12% 时报出（或读不出且说明里给出原因）；测量误差 = 实测压缩量与真实值之差的平均绝对值（只算读得出的）。“远近变化”= 拍摄距离变为 0.75 倍（宽高同比缩小），不应误报。");
        sb.AppendLine();
        sb.AppendLine("| 工况 | 误报 | 8% 降级 | 检出 | 测量误差 | 读不出 | 读不出且说明原因 | 各压缩比实测（Code128 X=3） | 明细 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|");

        var refs = new Dictionary<string, double>();
        foreach (CodeSample s in CodeSamples())
        {
            (GrayImage img, ImageRect rect) = RenderCode(s, 1.0);
            InspectionReport r = await InspectCode(inspector, img, rect, null);
            refs[s.Name] = r.Zones[0].Quality!.Metrics.Single(m => m.Key == "symbol_aspect").Value;
        }

        var conds = Conditions().Append(new Cond("远近变化 ×0.75", g => g)).ToArray();
        foreach (Cond c in conds)
        {
            int fp = 0;
            int fpN = 0;
            int det = 0;
            int detN = 0;
            int warned = 0;
            int warnN = 0;
            int unreadable = 0;
            int explained = 0;
            var errs = new List<double>();
            var series = new List<string>();
            var notes = new List<string>();
            foreach (CodeSample s in CodeSamples())
            {
                foreach (double ratio in Ratios)
                {
                    double scale = c.Name.StartsWith("远近") ? 0.75 : 1;
                    (GrayImage raw, ImageRect rect) = RenderCode(s, ratio, scale);
                    GrayImage img = c.Apply(raw.Clone());
                    rect = ScaleRect(rect, raw, img);
                    InspectionReport r = await InspectCode(inspector, img, rect, refs[s.Name]);
                    ZoneResult z = r.Zones.Single(x => x.ZoneId == "b");
                    bool flagged = z.Findings.Any(f => f.Code == "barcode_compressed");
                    bool wrongDir = z.Findings.Any(f => f.Code == "barcode_stretched");
                    QualityMetric? devMetric = z.Quality?.Metrics.FirstOrDefault(m => m.Key == "width_deviation");
                    Finding? unread = z.Findings.FirstOrDefault(f => f.Code == "code_unreadable");
                    QualityMetric? aspect = z.Quality?.Metrics.FirstOrDefault(m => m.Key == "symbol_aspect");
                    double? measured = aspect != null ? 1 - aspect.Value / refs[s.Name] : null;
                    if (measured.HasValue && unread == null)
                    {
                        errs.Add(Math.Abs(measured.Value - (1 - ratio)));
                    }

                    if (unread != null)
                    {
                        unreadable++;
                        if (unread.Message.Contains("可能原因"))
                        {
                            explained++;
                        }
                    }

                    if (ratio >= 0.97)
                    {
                        fpN++;
                        if (flagged || wrongDir)
                        {
                            fp++;
                            notes.Add($"误报{(wrongDir ? "拉伸" : "")} {s.Name} {ratio:0.00} 测得 {measured:P0}");
                        }
                    }
                    else if (ratio > 0.9)
                    {
                        // 8% 处于 C 级区间：只要求等级被降下来，不要求判 NG。
                        warnN++;
                        if (devMetric != null && devMetric.Grade < 4)
                        {
                            warned++;
                        }
                    }
                    else
                    {
                        detN++;
                        if (flagged || (unread != null && unread.Message.Contains("可能原因")))
                        {
                            det++;
                        }
                        else
                        {
                            notes.Add($"漏 {s.Name} {ratio:0.00}{(measured.HasValue ? $" 测得 {measured:P0}" : " 测不出")}{(unread != null ? " 读不出" : "")}");
                        }
                    }

                    if (Environment.GetEnvironmentVariable("BENCH_VERBOSE") is string vb && c.Name.Contains(vb))
                    {
                        Console.WriteLine($"  [{c.Name}] {s.Name} {ratio:0.00} measured={measured:P1} unread={unread != null} q={z.Quality?.Letter} metrics={z.Quality?.Metrics.Count} | {string.Join("; ", z.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => f.Code + ":" + f.Message))}");
                    }

                    if (s.Name == "Code128 X=3")
                    {
                        series.Add(measured.HasValue ? $"{measured:P0}" : "—");
                    }
                }
            }

            string row = $"| {c.Name} | {fp}/{fpN} | {warned}/{warnN} | {det}/{detN} | {(errs.Count == 0 ? "-" : errs.Average().ToString("P1"))} | {unreadable} | {explained} | {string.Join(" ", series)} | {string.Join("；", notes.Take(5))}{(notes.Count > 5 ? $" 等 {notes.Count} 项" : "")} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    // ======================= 3. 趋势预警 =======================

    private static InspectionReport TrendReport(double grade)
    {
        // 用符号反差表示一张一维码的打印质量；grade 为 0–4 连续等级，换算回 SC(%)。
        double sc = Math.Clamp(20 + grade / 4 * 55, 0, 100);
        var q = new QualityResult { Grade = Math.Clamp(grade, 0, 4) };
        q.Metrics.Add(new QualityMetric("symbol_contrast", "符号反差 SC", sc, Math.Floor(Math.Clamp(grade, 0, 4)), "%"));
        var report = new InspectionReport { ImageWidth = 1000, ImageHeight = 800 };
        report.Zones.Add(new ZoneResult { ZoneId = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Quality = q, Verdict = grade >= 1.5 ? EVerdict.Pass : EVerdict.Fail });
        return report;
    }

    private static double Gauss(Random rnd)
    {
        return Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
    }

    private static void Trends(StringBuilder sb)
    {
        sb.AppendLine("## 3. 趋势预警（默认参数：基线 30 张、窗口 20 张、下降 0.75 级、要求 C）");
        sb.AppendLine();
        sb.AppendLine("### 3a. 稳定质量下的误报（每种 5000 张，等级 = 3.4 + 噪声，另加偶发异常张）");
        sb.AppendLine();
        sb.AppendLine("| 噪声 σ(级) | 偶发异常 | 出现过预警的张数 | 新预警次数 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (double sigma in new[] { 0.1, 0.3, 0.5, 0.8 })
        {
            foreach (double outlier in new[] { 0.0, 0.02 })
            {
                var m = new QualityTrendMonitor();
                var recipe = Recipe();
                var rnd = new Random(42);
                int alerted = 0;
                int fresh = 0;
                for (int i = 0; i < 5000; i++)
                {
                    double g = rnd.NextDouble() < outlier ? 0 : 3.4 + sigma * Gauss(rnd);
                    IReadOnlyList<TrendAlert> a = m.Observe(TrendReport(g), recipe);
                    alerted += a.Count > 0 ? 1 : 0;
                    fresh += a.Count(x => x.IsNew);
                }

                string row = $"| {sigma:0.0} | {outlier:P0} 张为 F | {alerted} | {fresh} |";
                sb.AppendLine(row);
                Console.WriteLine(row);
            }
        }

        sb.AppendLine();
        sb.AppendLine("### 3b. 下滑时的提前量（等级从 3.6 线性降到 0，噪声 σ0.3；“首张不合格”= 第一张低于 C）");
        sb.AppendLine();
        sb.AppendLine("| 下滑过程 | 首次预警在第几张（类型） | 首张不合格在第几张 | 提前张数 | 预警时最近平均 |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach ((string name, Func<int, double> f) in new (string, Func<int, double>)[]
        {
            ("200 张内降完（快）", i => 3.6 - Math.Max(0, i - 30) * 3.6 / 200),
            ("1000 张内降完", i => 3.6 - Math.Max(0, i - 30) * 3.6 / 1000),
            ("5000 张内降完（很慢）", i => 3.6 - Math.Max(0, i - 30) * 3.6 / 5000),
            ("第 300 张突降到 2.0", i => i < 300 ? 3.6 : 2.0),
            ("第 300 张突降到 0.8", i => i < 300 ? 3.6 : 0.8),
        })
        {
            var m = new QualityTrendMonitor();
            var recipe = Recipe();
            var rnd = new Random(7);
            int firstAlert = -1;
            int firstFail = -1;
            string kind = "";
            double atAlert = 0;
            for (int i = 0; i < 6000; i++)
            {
                double g = f(i) + 0.3 * Gauss(rnd);
                IReadOnlyList<TrendAlert> a = m.Observe(TrendReport(g), recipe);
                if (firstAlert < 0 && a.Count > 0)
                {
                    firstAlert = i;
                    TrendAlert first = a.OrderBy(x => x.MetricKey == "_overall" ? 0 : 1).First();
                    kind = first.Kind.ToString();
                    atAlert = first.Current;
                }

                if (firstFail < 0 && g < 1.5)
                {
                    firstFail = i;
                }

                if (firstAlert >= 0 && firstFail >= 0)
                {
                    break;
                }
            }

            string row = $"| {name} | {firstAlert}（{kind}） | {firstFail} | {firstFail - firstAlert} | {atAlert:F2} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    private static InspectionRecipe Recipe()
    {
        var r = new InspectionRecipe { Name = "trend" };
        r.Zones.Add(new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D });
        return r;
    }

    /// <summary>真实流水线：60 张正常（有噪声、曝光抖动 ±8%、位置抖动），之后墨色每张变淡 1.5 级灰度。</summary>
    private static async Task TrendPipelineAsync(StringBuilder sb)
    {
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        var recipe = new InspectionRecipe { Name = "fade", ImageWidth = 700, ImageHeight = 300, ZoningMode = EZoningMode.Manual };
        var zone = new Zone { Id = "b", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = new ImageRect(70, 60, 520, 160) };
        recipe.Zones.Add(zone);
        var monitor = new QualityTrendMonitor();
        var rnd = new Random(3);
        int firstAlert = -1;
        int firstFail = -1;
        int stableAlerts = 0;
        string alertText = "";
        for (int i = 0; i < 200; i++)
        {
            int inkLevel = (int)Math.Min(200, Ink + Math.Max(0, i - 60) * 1.5);
            GrayImage img = new GrayImage(700, 300);
            Array.Fill(img.Pixels, Paper);
            BitMatrix m = new MultiFormatWriter().encode("AB12345678", BarcodeFormat.CODE_128, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });
            int ox = 110 + rnd.Next(-6, 7);
            int oy = 90 + rnd.Next(-6, 7);
            for (int c = 0; c < m.Width; c++)
            {
                if (!m[c, 0])
                {
                    continue;
                }

                for (int dy = 0; dy < 100; dy++)
                {
                    for (int dx = 0; dx < 3; dx++)
                    {
                        img[ox + c * 3 + dx, oy + dy] = (byte)inkLevel;
                    }
                }
            }

            img = Degrade.Blur(img, 0.8);
            Degrade.Gain(img, 1 + (rnd.NextDouble() - 0.5) * 0.16);
            Degrade.Noise(img, 6, i);
            InspectionReport r = await inspector.InspectAsync(new InspectionRequest(img, recipe));
            IReadOnlyList<TrendAlert> alerts = monitor.Observe(r, recipe);
            ZoneResult z = r.Zones.Single(x => x.ZoneId == "b");
            if (i < 60 && alerts.Count > 0)
            {
                stableAlerts++;
            }

            if (firstAlert < 0 && alerts.Count > 0 && i >= 60)
            {
                firstAlert = i;
                alertText = alerts[0].ToString();
            }

            if (firstFail < 0 && z.Verdict == EVerdict.Fail)
            {
                firstFail = i;
            }

            if (firstAlert >= 0 && firstFail >= 0)
            {
                break;
            }
        }

        sb.AppendLine("### 3c. 真实流水线：墨色渐淡（前 60 张正常，含噪声、曝光 ±8%、位置抖动；之后墨色每张变淡 1.5 灰度级）");
        sb.AppendLine();
        sb.AppendLine($"- 前 60 张正常段出现预警的张数：{stableAlerts}");
        sb.AppendLine($"- 首次预警：第 {firstAlert} 张（开始变淡后第 {firstAlert - 60} 张）：{alertText}");
        sb.AppendLine($"- 首张判 NG：第 {firstFail} 张；预警提前 {firstFail - firstAlert} 张");
        sb.AppendLine();
        Console.WriteLine($"pipeline stable={stableAlerts} alert={firstAlert} fail={firstFail}");
    }
}
