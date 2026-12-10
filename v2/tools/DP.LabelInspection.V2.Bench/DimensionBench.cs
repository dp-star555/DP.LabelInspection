using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;
using SkiaSharp;

namespace DP.LabelInspection.V2.Bench;

/// <summary>
/// 字符多维度分析基准：每种单字印刷缺陷由哪些维度“看见”（目标字该维度 ≤ C），
/// 以及各成像工况下良品被各维度误标的比例。用于判断每个维度在哪些场景可靠、哪些场景不可靠。
/// </summary>
/// <remarks>调试：BENCH_ONLY=缺陷名片段（逗号分隔，“良品”跑 5b）只跑部分并打印逐字维度；BENCH_DIM=维度键只打印该维度及说明；
/// BENCH_DUMP=维度键（配 BENCH_DUMP_COND=工况名，默认“清晰”）打印良品该维度的全部取值，用来看分布、定阈值。</remarks>
internal static class DimensionBench
{
    private const byte Paper = 232;
    private const byte Ink = 28;

    internal enum EDim
    {
        None,
        Faded,
        Mottled,
        Thin,
        Bold,
        Blurred,
        Ragged,
        Voids,
        Broken,
        Spot,
        Jumped,
        Shrunk,
        Squeezed,
    }

    private sealed record Sample(string Text, string Family, float Size, bool Bold = false);

    /// <summary>每个样本里都有出现 ≥3 次的字（同字一致性要用）。</summary>
    private static Sample[] Samples()
    {
        return new[]
        {
            new Sample("2024-0220-2002", "DejaVu Sans Mono", 40),
            new Sample("BATCH 80808088", "Liberation Sans", 40),
            new Sample("P/N 1211-2112", "DejaVu Serif", 40, Bold: true),
            new Sample("批次20220202", "WenQuanYi Zen Hei", 40),
            new Sample("QTY 2020 0220", "Liberation Sans", 24),
        };
    }

    internal static string Name(EDim d)
    {
        return d switch
        {
            EDim.Faded => "单字墨淡",
            EDim.Mottled => "墨色斑驳",
            EDim.Thin => "笔画变细",
            EDim.Bold => "笔画变粗",
            EDim.Blurred => "单字拖墨模糊",
            EDim.Ragged => "边缘毛刺",
            EDim.Voids => "针孔空洞",
            EDim.Broken => "断笔",
            EDim.Spot => "粘附污点",
            EDim.Jumped => "跳字（上移 15%）",
            EDim.Shrunk => "字变小 80%",
            EDim.Squeezed => "字被挤窄 75%",
            _ => "良品",
        };
    }

    private static readonly (string Key, string Name)[] Dims = CharacterDimensions.All.Where(d => d.Key != CharacterDimensions.Readability).ToArray();

    public static async Task RunAsync(StringBuilder sb, IReadOnlyList<(string Name, Func<GrayImage, GrayImage> Apply)> conditions)
    {
        var inspector = new LabelInspector(new Engines.InspectionEngines());
        sb.AppendLine("## 5. 字符多维度分析（每个维度能看见什么、在哪些成像条件下会误标）");
        sb.AppendLine();
        sb.AppendLine($"样本：{string.Join("、", Samples().Select(s => $"“{s.Text}”{s.Family.Split(' ')[0]} {s.Size}px"))}。字符身份来自固定期望值，无字库（形状维度用同字一致性）。");
        sb.AppendLine("“看见” = 目标字在该维度 ≤ C（等级 < 2.5）。区域判定列是现有评级（不含新维度）是否已判 NG。");
        sb.AppendLine();

        EDim[] defects = Enum.GetValues<EDim>().Where(d => d != EDim.None).ToArray();
        var printConds = conditions.Where(c => c.Name is "清晰" or "噪声 σ12" or "模糊 σ1" or "JPEG 质量 30").ToList();
        sb.AppendLine("### 5a. 单字缺陷由哪些维度看见（清晰 / 噪声 σ12 / 模糊 σ1 / JPEG 30 合计）");
        sb.AppendLine();
        sb.AppendLine("| 缺陷 | " + string.Join(" | ", Dims.Select(d => d.Name)) + " | 区域已判 NG |");
        sb.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", Dims.Length + 2)));
        string? only = Environment.GetEnvironmentVariable("BENCH_ONLY");
        foreach (EDim d in defects.Where(d => only == null || only.Split(',').Any(o => Name(d).Contains(o))))
        {
            var hits = new int[Dims.Length];
            int total = 0;
            int zoneNg = 0;
            foreach (var cond in printConds)
            {
                foreach (Sample s in Samples())
                {
                    (GrayImage img, ImageRect rect, string text, ImageRect target) = Render(s, d);
                    GrayImage g = cond.Apply(img);
                    ZoneResult z = await Inspect(inspector, g, rect, text);
                    total++;
                    zoneNg += z.Verdict >= EVerdict.Fail ? 1 : 0;
                    CharacterResult? c = z.Characters.Where(c => c.Rect.Intersect(target).Area > 0).OrderByDescending(c => c.Rect.Intersect(target).Area).FirstOrDefault();
                    for (int k = 0; k < Dims.Length; k++)
                    {
                        DimensionScore? ds = c?.Dimensions.FirstOrDefault(x => x.Key == Dims[k].Key);
                        if (ds != null && ds.Grade < 2.5)
                        {
                            hits[k]++;
                        }
                    }

                    if (only != null || (Environment.GetEnvironmentVariable("BENCH_VERBOSE") is string v && Name(d).Contains(v)))
                    {
                        Console.WriteLine($"  {Name(d)} {cond.Name} {s.Text}: target='{c?.Char}' {string.Join(" ", c?.Dimensions.Where(x => Environment.GetEnvironmentVariable("BENCH_DIM") is not string bd || x.Key == bd).Select(x => $"{x.Name}={x.Grade:F1}({x.Value}) {(Environment.GetEnvironmentVariable("BENCH_DIM") != null ? x.Note : "")}") ?? Array.Empty<string>())}");
                    }
                }
            }

            string row = $"| {Name(d)} | {string.Join(" | ", hits.Select(h => Cell(h, total)))} | {zoneNg}/{total} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
        sb.AppendLine("### 5b. 良品在各成像工况下被误标的字所占比例（越低越好；“-”= 该维度测不到）");
        sb.AppendLine();
        sb.AppendLine("| 工况 | " + string.Join(" | ", Dims.Select(d => d.Name)) + " |");
        sb.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", Dims.Length + 1)));
        foreach (var cond in conditions.Where(c => only == null || only.Contains("良品")))
        {
            var flagged = new int[Dims.Length];
            var measured = new int[Dims.Length];
            foreach (Sample s in Samples())
            {
                (GrayImage img, ImageRect rect, string text, _) = Render(s, EDim.None);
                ZoneResult z = await Inspect(inspector, cond.Apply(img), Scale(rect, img, cond.Apply), text);
                foreach (CharacterResult c in z.Characters)
                {
                    for (int k = 0; k < Dims.Length; k++)
                    {
                        DimensionScore? ds = c.Dimensions.FirstOrDefault(x => x.Key == Dims[k].Key);
                        if (ds == null)
                        {
                            continue;
                        }

                        measured[k]++;
                        if (Environment.GetEnvironmentVariable("BENCH_DUMP") is string dump && dump == ds.Key && cond.Name == (Environment.GetEnvironmentVariable("BENCH_DUMP_COND") ?? "清晰"))
                        {
                            Console.WriteLine($"  dump {s.Text} '{c.Char}' {ds.Value} g={ds.Grade:F1} {ds.Note}");
                        }

                        if (ds.Grade < 2.5)
                        {
                            flagged[k]++;
                            if (Environment.GetEnvironmentVariable("BENCH_VERBOSE") is "良品")
                            {
                                Console.WriteLine($"  良品 {cond.Name} {s.Text} '{c.Char}' {ds.Name}={ds.Grade:F1} {ds.Note}");
                            }
                        }
                    }
                }
            }

            string row = $"| {cond.Name} | {string.Join(" | ", Enumerable.Range(0, Dims.Length).Select(k => measured[k] == 0 ? "-" : $"{100.0 * flagged[k] / measured[k]:F0}%"))} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    private static string Cell(int hits, int total)
    {
        return hits == 0 ? "·" : $"{hits}/{total}";
    }

    private static ImageRect Scale(ImageRect rect, GrayImage raw, Func<GrayImage, GrayImage> apply)
    {
        // 只有降分辨率会改尺寸：用一张同尺寸空图探测缩放比例。
        GrayImage probe = apply(new GrayImage(raw.Width, raw.Height));
        double fx = probe.Width / (double)raw.Width;
        double fy = probe.Height / (double)raw.Height;
        return new ImageRect((int)(rect.X * fx), (int)(rect.Y * fy), Math.Max(1, (int)(rect.Width * fx)), Math.Max(1, (int)(rect.Height * fy)));
    }

    private static async Task<ZoneResult> Inspect(LabelInspector inspector, GrayImage img, ImageRect rect, string text)
    {
        var recipe = new InspectionRecipe { Name = "dims", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        int pad = Math.Max(8, rect.Height / 2);
        var zone = new Zone { Id = "t", Name = "文字", Kind = EZoneKind.Text, Tasks = EZoneTasks.Grade, Rect = rect.Inflate(pad, pad).ClampTo(img.Width, img.Height) };
        zone.Content.Expected = text;
        recipe.Zones.Add(zone);
        InspectionReport rep = await inspector.InspectAsync(new InspectionRequest(img, recipe));
        return rep.Zones.Single();
    }

    // ------------------------------------------------------------ 渲染与缺陷

    private static (GrayImage Img, ImageRect Text, string Expected, ImageRect Target) Render(Sample s, EDim defect)
    {
        using SKTypeface tf = SKFontManager.Default.MatchFamily(s.Family, s.Bold ? SKFontStyle.Bold : SKFontStyle.Normal)
            ?? (s.Family.Contains("WenQuanYi") ? SKFontManager.Default.MatchCharacter('批') : SKTypeface.Default);
        using var ink = new SKPaint { Color = new SKColor(Ink, Ink, Ink), IsAntialias = true, Typeface = tf, TextSize = s.Size };
        var chars = new List<string>();
        var en = System.Globalization.StringInfo.GetTextElementEnumerator(s.Text);
        while (en.MoveNext())
        {
            chars.Add(en.GetTextElement());
        }

        int margin = (int)(s.Size * 1.2);
        float x = margin;
        var origins = new List<float>();
        foreach (string c in chars)
        {
            origins.Add(x);
            x += ink.MeasureText(c);
        }

        int w = (int)Math.Ceiling(x) + margin;
        int h = (int)(s.Size * 3);
        float baseline = h / 2f + s.Size * 0.35f;
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(Paper, Paper, Paper));
        var boxes = new List<SKRect>();
        for (int i = 0; i < chars.Count; i++)
        {
            var b = new SKRect();
            ink.MeasureText(chars[i], ref b);
            b.Offset(origins[i], baseline);
            boxes.Add(b);
            canvas.DrawText(chars[i], origins[i], baseline, ink);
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

        // 目标字：出现次数最多的字里居中的一个（形状维度靠同字一致性）。
        string common = chars.Where(c => c.Trim().Length > 0 && char.IsLetterOrDigit(c[0])).GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key;
        int mid = chars.Count / 2;
        int target = Enumerable.Range(0, chars.Count).Where(i => chars[i] == common).OrderBy(i => Math.Abs(i - mid)).First();
        SKRect tb = boxes[target];
        var tr = ImageRect.FromBounds((int)Math.Floor(tb.Left), (int)Math.Floor(tb.Top), (int)Math.Ceiling(tb.Right), (int)Math.Ceiling(tb.Bottom));
        Apply(img, tr, defect, s.Size, target);
        var rect = ImageRect.FromBounds((int)boxes.Min(b => b.Left), (int)boxes.Min(b => b.Top), (int)Math.Ceiling(boxes.Max(b => b.Right)), (int)Math.Ceiling(boxes.Max(b => b.Bottom)));
        return (img, rect.Inflate(0, (int)(s.Size * 0.2)), string.Concat(chars).Replace(" ", ""), tr);
    }

    /// <summary>只改目标字（字框外扩一点）的像素。</summary>
    private static void Apply(GrayImage img, ImageRect box, EDim d, float size, int seed)
    {
        var rnd = new Random(seed * 31 + (int)d);
        ImageRect area = box.Inflate(2, 2).ClampTo(img.Width, img.Height);
        GrayImage src = img.Clone();
        double stroke = Math.Max(2, size * 0.09);
        switch (d)
        {
            case EDim.Faded:
                ForEach(area, (x, y) => img[x, y] = (byte)(Paper - (Paper - src[x, y]) * 0.42));
                break;
            case EDim.Mottled:
            {
                // 低频斑驳：几块墨量只有一半的斑块（色带褶皱/墨量不均），斑块中心落在笔画上。
                var inkPts = new List<(int X, int Y)>();
                ForEach(box, (x, y) =>
                {
                    if (src[x, y] < (Paper + Ink) / 2)
                    {
                        inkPts.Add((x, y));
                    }
                });
                var blobs = Enumerable.Range(0, 4).Select(_ => inkPts[rnd.Next(inkPts.Count)]).Select(p => (X: (double)p.X, Y: (double)p.Y, R: size * 0.18)).ToArray();
                ForEach(area, (x, y) =>
                {
                    double k = blobs.Any(b => (x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y) < b.R * b.R) ? 0.5 : 1;
                    img[x, y] = (byte)(Paper - (Paper - src[x, y]) * k);
                });
                break;
            }

            case EDim.Thin:
                ForEach(area, (x, y) => img[x, y] = Max3(src, x, y));
                break;
            case EDim.Bold:
                ForEach(area, (x, y) => img[x, y] = Min3(src, x, y));
                break;
            case EDim.Blurred:
            {
                GrayImage b = Degrade.Blur(src, 1.6);
                ForEach(area, (x, y) => img[x, y] = b[x, y]);
                break;
            }

            case EDim.Ragged:
                // 边缘像素随机推进/后退一个像素（毛边、锯齿）。
                ForEach(area, (x, y) =>
                {
                    byte lo = Min3(src, x, y);
                    byte hi = Max3(src, x, y);
                    if (hi - lo > 80 && rnd.NextDouble() < 0.55)
                    {
                        img[x, y] = rnd.NextDouble() < 0.5 ? lo : hi;
                    }
                });
                break;
            case EDim.Voids:
            {
                // 针孔：笔画芯里随机 12 个亮点（色带针孔、缺墨点）。笔画够粗（5×5 全是墨）处 r=1 的小圆，否则单个像素。
                var core = new List<(int X, int Y, bool Wide)>();
                ForEach(box, (x, y) =>
                {
                    if (Max3(src, x, y) < (Paper + Ink) / 2)
                    {
                        bool wide = true;
                        for (int dy = -2; dy <= 2 && wide; dy++)
                        {
                            for (int dx = -2; dx <= 2 && wide; dx++)
                            {
                                wide = src.GetClamped(x + dx, y + dy) < (Paper + Ink) / 2;
                            }
                        }

                        core.Add((x, y, wide));
                    }
                });
                for (int i = 0; i < 12 && core.Count > 0; i++)
                {
                    var p = core[rnd.Next(core.Count)];
                    Disk(img, p.X, p.Y, p.Wide ? 1.0 : 0.4, Paper);
                }

                break;
            }
            case EDim.Broken:
            {
                int gap = (int)Math.Max(3, size * 0.1);
                int cx = box.X + box.Width / 2;
                ForEach(new ImageRect(cx - gap / 2, area.Y, gap, area.Height).ClampTo(img.Width, img.Height), (x, y) => img[x, y] = Paper);
                break;
            }

            case EDim.Spot:
                Disk(img, box.Right - (int)(stroke * 0.3), box.Y + (int)(stroke * 0.3), size * 0.12, Ink);
                break;
            case EDim.Jumped:
            {
                int dy = (int)Math.Round(box.Height * 0.15);
                ForEach(area, (x, y) => img[x, y] = Paper);
                ForEach(area, (x, y) =>
                {
                    if (y - dy >= 0)
                    {
                        img[x, y - dy] = src[x, y];
                    }
                });
                break;
            }

            case EDim.Shrunk:
                Resample(img, src, area, box, 0.8, 0.8);
                break;
            case EDim.Squeezed:
                Resample(img, src, area, box, 0.75, 1.0);
                break;
        }
    }

    /// <summary>以字底中点为锚缩放字（sx, sy），空出的地方补纸色。</summary>
    private static void Resample(GrayImage img, GrayImage src, ImageRect area, ImageRect box, double sx, double sy)
    {
        double ax = box.X + box.Width / 2.0;
        double ay = box.Bottom;
        ForEach(area, (x, y) =>
        {
            double u = ax + (x - ax) / sx;
            double v = ay + (y - ay) / sy;
            img[x, y] = u >= area.X && u < area.Right - 1 && v >= area.Y && v < area.Bottom - 1 ? (byte)Math.Round(src.Sample(u, v)) : Paper;
        });
    }

    private static void ForEach(ImageRect r, Action<int, int> f)
    {
        for (int y = r.Y; y < r.Bottom; y++)
        {
            for (int x = r.X; x < r.Right; x++)
            {
                f(x, y);
            }
        }
    }

    private static byte Min3(GrayImage g, int x, int y)
    {
        int m = 255;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                m = Math.Min(m, g.GetClamped(x + dx, y + dy));
            }
        }

        return (byte)m;
    }

    private static byte Max3(GrayImage g, int x, int y)
    {
        int m = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                m = Math.Max(m, g.GetClamped(x + dx, y + dy));
            }
        }

        return (byte)m;
    }

    private static void Disk(GrayImage img, int cx, int cy, double r, byte v)
    {
        for (int y = (int)(cy - r); y <= cy + r; y++)
        {
            for (int x = (int)(cx - r); x <= cx + r; x++)
            {
                if (x >= 0 && y >= 0 && x < img.Width && y < img.Height && (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r)
                {
                    img[x, y] = v;
                }
            }
        }
    }
}
