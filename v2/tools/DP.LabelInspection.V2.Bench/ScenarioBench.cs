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

namespace DP.LabelInspection.V2.Bench;

/// <summary>
/// 识别 × 质量的多场景矩阵：同一批码（一维/QR/DM，良品与墨淡两种印刷）在各成像工况下，
/// 能不能读、读得稳不稳（识别余量）、读得出但质量不合格、读不出但印刷本身不差、有没有标出成像问题。
/// 用来回答“哪种现场条件先伤识别、哪种先伤质量”。
/// </summary>
internal static class ScenarioBench
{
    private const byte Paper = 232;

    private sealed record Item(string Name, EZoneKind Kind, Func<(GrayImage Img, ImageRect Rect)> Render);

    private static List<Item> Items()
    {
        var items = new List<Item>();
        foreach (QualityBench.CodeSample s in QualityBench.CodeSamples().Where(c => c.Name.StartsWith("Code128", StringComparison.Ordinal)))
        {
            items.Add(new Item(s.Name, EZoneKind.Barcode1D, () => QualityBench.RenderCode(s, 1.0)));
            items.Add(new Item(s.Name + " 墨淡", EZoneKind.Barcode1D, () =>
            {
                (GrayImage img, ImageRect r) = QualityBench.RenderCode(s, 1.0);
                Degrade.InkLevel(img, Paper, 160);
                return (img, r);
            }));
        }

        foreach (MatrixBench.Sample s in MatrixBench.Samples())
        {
            items.Add(new Item(s.Name, s.Kind, () => MatrixBench.Render(s, MatrixBench.EPrint.None)));
            items.Add(new Item(s.Name + " 墨淡", s.Kind, () => MatrixBench.Render(s, MatrixBench.EPrint.Faded)));
        }

        return items;
    }

    public static async Task RunAsync(StringBuilder sb, IReadOnlyList<(string Name, Func<GrayImage, GrayImage> Apply)> conditions)
    {
        var inspector = new LabelInspector(new InspectionEngines { BarcodeReader = new ZxingBarcodeReader() });
        List<Item> items = Items();
        sb.AppendLine("## 6. 识别 × 质量的多场景矩阵（同一批码在各成像工况下）");
        sb.AppendLine();
        sb.AppendLine($"码：{string.Join("、", items.Select(i => i.Name))}，共 {items.Count} 个。开启识别余量（策略 MeasureRecognitionMargin）：读出后分别降反差、加模糊、加噪声，各 4 级重读。");
        sb.AppendLine("列：读出 = 内容正确读出；余量 = 读出者在反差/模糊/噪声三个方向的平均级数（0–4），余量 ≤1 = 最弱方向 ≤1 级的个数；读出·质量 NG = 读得出但印刷质量不合格；");
        sb.AppendLine("读不出·印刷测量 ≥C = 读不出、但除“译码”外的印刷测量项不差（多半是成像或分辨率问题）；成像问题 = 标出了成像方面的问题（复核，不算印刷 NG）。");
        sb.AppendLine();
        sb.AppendLine("| 工况 | 读出 | 余量 反差/模糊/噪声 | 余量 ≤1 | 读出·质量 NG | 读不出·印刷测量 ≥C | 成像问题 | 区域判 NG |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        string? only = Environment.GetEnvironmentVariable("BENCH_COND");
        foreach (var cond in conditions.Where(c => only == null || c.Name.Contains(only)))
        {
            int read = 0, lowMargin = 0, readQualityNg = 0, unreadPrintOk = 0, imaging = 0, ng = 0;
            var margins = new List<int>();
            var axes = new Dictionary<string, List<int>>();
            foreach (Item item in items)
            {
                (GrayImage raw, ImageRect rect) = item.Render();
                GrayImage img = cond.Apply(raw.Clone());
                ImageRect r = QualityBench.ScaleRect(rect, raw, img);
                ZoneResult z = await Inspect(inspector, img, r, item.Kind);
                bool ok = z.ReadStatus is EReadStatus.Read or EReadStatus.Uncertain && z.Recognition != null;
                if (ok)
                {
                    read++;
                    if (z.Recognition!.Margin is int m)
                    {
                        foreach (var kv in z.Recognition.MarginLevels!)
                        {
                            (axes.TryGetValue(kv.Key, out var l) ? l : axes[kv.Key] = new List<int>()).Add(kv.Value);
                        }

                        margins.Add(m);
                        lowMargin += m <= 1 ? 1 : 0;
                    }

                    readQualityNg += z.QualityVerdict >= EVerdict.Fail ? 1 : 0;
                }
                else if (z.Quality?.PrintOnlyGrade is double pg && pg >= 1.5)
                {
                    unreadPrintOk++;
                }

                imaging += z.ImagingVerdict >= EVerdict.Review ? 1 : 0;
                ng += z.Verdict >= EVerdict.Fail ? 1 : 0;
                if (Environment.GetEnvironmentVariable("BENCH_VERBOSE") == "scenario")
                {
                    Console.WriteLine($"  {cond.Name} {item.Name}: {z.ReadStatus} margin={z.Recognition?.Margin} {z.Recognition?.MarginNote} q={z.Quality?.Letter}/{z.QualityVerdict} print={z.Quality?.PrintOnlyGrade:F1} img={z.ImagingVerdict}");
                }
            }

            string avg = margins.Count == 0 ? "-" : string.Join(" / ", RecognitionMargin.Axes.Select(a => axes.TryGetValue(a.Key, out var l) ? l.Average().ToString("F1") : "-"));
            string row = $"| {cond.Name} | {read}/{items.Count} | {avg} | {lowMargin} | {readQualityNg} | {unreadPrintOk} | {imaging} | {ng} |";
            sb.AppendLine(row);
            Console.WriteLine(row);
        }

        sb.AppendLine();
    }

    private static async Task<ZoneResult> Inspect(LabelInspector inspector, GrayImage img, ImageRect r, EZoneKind kind)
    {
        int padX = kind == EZoneKind.Barcode1D ? r.Width / 12 + 6 : Math.Max(6, r.Width / 8);
        int padY = kind == EZoneKind.Barcode1D ? 8 : padX;
        var recipe = new InspectionRecipe { Name = "scenario", ImageWidth = img.Width, ImageHeight = img.Height, ZoningMode = EZoningMode.Manual };
        recipe.Policy.MeasureRecognitionMargin = true;
        recipe.Zones.Add(new Zone { Id = "s", Name = "码", Kind = kind, Rect = r.Inflate(padX, padY).ClampTo(img.Width, img.Height) });
        InspectionReport rep = await inspector.InspectAsync(new InspectionRequest(img, recipe));
        return rep.Zones.Single();
    }
}
