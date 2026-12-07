using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Binding;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Inspection;

/// <summary>
/// 检测入口（SDK 与 WPF 共用）。流程：
/// 配方校验 → 成像条件 → 锚点定位 → 生成区域（人工 / 自动 / 混合）→ 逐区域并行处理（隔离异常与超时）
/// → 数据绑定与交叉校验 → 汇总判定。
/// 任何一步的异常都转成报告中的 Error 发现，不向宿主抛出（取消除外）。
/// </summary>
public sealed class LabelInspector
{
    private readonly InspectionEngines _engines;

    public LabelInspector(InspectionEngines engines)
    {
        _engines = engines ?? throw new ArgumentNullException(nameof(engines));
    }

    public InspectionEngines Engines
    {
        get { return _engines; }
    }

    public Task<InspectionReport> InspectAsync(InspectionRequest request, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectCoreAsync(request, cancellationToken), cancellationToken);
    }

    /// <summary>仅运行自动分区（界面“自动分区预览 / 转为人工区”使用）。</summary>
    public AutoZoningResult ProposeZones(GrayImage image, InspectionRecipe recipe, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ImageRect> exclusions = recipe.ZoningMode == EZoningMode.Hybrid
            ? recipe.Zones.Select(z => z.Rect).ToList()
            : recipe.Zones.Where(z => z.Kind == EZoneKind.Ignore).Select(z => z.Rect).ToList();
        return new AutoZoner().Propose(image, exclusions, recipe.AutoZoning, _engines, cancellationToken);
    }

    private async Task<InspectionReport> InspectCoreAsync(InspectionRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        InspectionRecipe recipe = request.Recipe;
        GrayImage image = request.Image;
        var report = new InspectionReport
        {
            RecipeName = recipe.Name,
            ZoningMode = recipe.ZoningMode,
            JobId = request.Job?.JobId,
            ImageWidth = image.Width,
            ImageHeight = image.Height,
        };

        try
        {
            RecipeValidation validation = RecipeValidator.Validate(recipe);
            foreach (string e in validation.Errors)
            {
                report.Findings.Add(new Finding("recipe_invalid", EVerdict.Error, e));
            }

            if (!validation.IsValid)
            {
                return Finish(report, sw);
            }

            if (request.Job != null && request.Job.IsExpired(DateTimeOffset.Now))
            {
                report.Findings.Add(new Finding("job_data_expired", EVerdict.Fail, $"下发数据 {request.Job.JobId} 已过期"));
            }

            bool needsGeometry = recipe.ZoningMode != EZoningMode.Auto;
            if (needsGeometry && recipe.ImageWidth > 0 && recipe.ImageHeight > 0 && (recipe.ImageWidth != image.Width || recipe.ImageHeight != image.Height))
            {
                report.Findings.Add(new Finding("image_size_mismatch", EVerdict.Error, $"图像尺寸 {image.Width}x{image.Height} 与配方 {recipe.ImageWidth}x{recipe.ImageHeight} 不一致"));
                return Finish(report, sw);
            }

            report.ImageQuality = ImageQualityAnalyzer.Analyze(image);
            if (!report.ImageQuality.Adequate)
            {
                report.Findings.Add(new Finding("image_poor", recipe.Policy.PoorImage, $"整图对比度 {report.ImageQuality.Contrast:F0}% 过低，检查光源/曝光"));
            }

            if (needsGeometry && recipe.Anchor.Enabled)
            {
                GrayImage template = ImageOps.DecodeReference(recipe.Anchor.Template!);
                MatchResult m = TemplateMatcher.Search(image, template, recipe.Anchor.Rect.X, recipe.Anchor.Rect.Y, recipe.Anchor.SearchRadius);
                report.AnchorScore = Math.Round(m.Score, 3);
                if (m.Score < recipe.Anchor.MinScore)
                {
                    report.Findings.Add(new Finding("anchor_not_found", EVerdict.Fail, $"定位失败：锚点相关度 {m.Score:F2} < {recipe.Anchor.MinScore:F2}（标签缺失/严重偏移/锚点印刷缺陷）", recipe.Anchor.Rect));
                    return Finish(report, sw);
                }

                report.OffsetX = m.X - recipe.Anchor.Rect.X;
                report.OffsetY = m.Y - recipe.Anchor.Rect.Y;
            }

            ct.ThrowIfCancellationRequested();
            var zones = new List<Zone>();
            var cache = new Dictionary<string, BarcodeReading>();
            var hri = new List<(string, string)>();
            if (recipe.ZoningMode != EZoningMode.Auto)
            {
                foreach (Zone z in recipe.Zones.Where(z => z.Kind != EZoneKind.Ignore))
                {
                    Zone c = z.Clone();
                    c.Rect = z.Rect.Offset(report.OffsetX, report.OffsetY);
                    zones.Add(c);
                }
            }

            if (recipe.ZoningMode != EZoningMode.Manual)
            {
                IReadOnlyList<ImageRect> exclusions = recipe.ZoningMode == EZoningMode.Hybrid
                    ? recipe.Zones.Select(z => z.Rect.Offset(report.OffsetX, report.OffsetY)).ToList()
                    : recipe.Zones.Where(z => z.Kind == EZoneKind.Ignore).Select(z => z.Rect).ToList();
                AutoZoningResult auto = new AutoZoner().Propose(image, exclusions, recipe.AutoZoning, _engines, ct);
                zones.AddRange(auto.Zones);
                foreach (var kv in auto.Readings)
                {
                    cache[kv.Key] = kv.Value;
                }

                hri.AddRange(auto.HumanReadableLinks);
                report.Findings.AddRange(auto.Findings);
                if (auto.Zones.Count == 0 && recipe.ZoningMode == EZoningMode.Auto)
                {
                    report.Findings.Add(new Finding("auto_no_objects", EVerdict.Fail, "自动分区未发现任何内容（空白标签或未拍到标签）"));
                }
            }

            report.Zones = await ProcessZonesAsync(image, zones, cache, recipe, ct).ConfigureAwait(false);

            BindingEvaluator.Evaluate(recipe, recipe.Bindings, hri, report.Zones, request.Job, report);

            if (recipe.ZoningMode != EZoningMode.Manual && recipe.AutoZoning.UnmatchedObjectVerdict != EVerdict.Pass)
            {
                var matched = new HashSet<string>(report.Bindings.Where(b => b.ZoneId != null).Select(b => b.ZoneId!));
                foreach ((string t, string c) in hri)
                {
                    matched.Add(t);
                }

                foreach (ZoneResult z in report.Zones.Where(z => z.Origin == EZoneOrigin.Auto && z.Recognition != null && !matched.Contains(z.ZoneId)))
                {
                    report.Findings.Add(new Finding("unexpected_object", recipe.AutoZoning.UnmatchedObjectVerdict, $"{z.Name}“{z.Recognition!.Text}”不对应任何下发字段", z.Rect));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            report.Findings.Add(new Finding("inspection_error", EVerdict.Error, $"检测异常：{ex.GetType().Name}: {ex.Message}"));
        }

        return Finish(report, sw);
    }

    private async Task<List<ZoneResult>> ProcessZonesAsync(GrayImage image, List<Zone> zones, Dictionary<string, BarcodeReading> cache, InspectionRecipe recipe, CancellationToken ct)
    {
        InspectionPolicy policy = recipe.Policy;
        var processor = new ZoneProcessor(_engines, policy, recipe.Grading);
        var results = new ZoneResult[zones.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, policy.MaxParallelZones), CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, zones.Count), options, async (i, token) =>
        {
            Zone zone = zones[i];
            cache.TryGetValue(zone.Id, out BarcodeReading? cached);
            var sw = Stopwatch.StartNew();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<ZoneResult> work = Task.Run(() => processor.Process(image, zone, cached, cts.Token), cts.Token);
            ZoneResult r;
            try
            {
                r = policy.ZoneTimeoutMs > 0
                    ? await work.WaitAsync(TimeSpan.FromMilliseconds(policy.ZoneTimeoutMs), token).ConfigureAwait(false)
                    : await work.ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                cts.Cancel();
                r = ErrorResult(zone, "zone_timeout", $"区域处理超时（>{policy.ZoneTimeoutMs}ms）");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                r = ErrorResult(zone, "zone_error", $"区域处理异常：{ex.GetType().Name}: {ex.Message}");
            }

            r.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            results[i] = r;
        }).ConfigureAwait(false);
        return results.ToList();
    }

    private static ZoneResult ErrorResult(Zone zone, string code, string message)
    {
        var r = new ZoneResult { ZoneId = zone.Id, Name = zone.DisplayName, Kind = zone.Kind, Origin = zone.Origin, Tasks = zone.Tasks, Rect = zone.Rect };
        r.Add(new Finding(code, EVerdict.Error, message, zone.Rect));
        r.ComputeVerdict();
        return r;
    }

    private static InspectionReport Finish(InspectionReport report, Stopwatch sw)
    {
        report.ComputeVerdict();
        report.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
        return report;
    }
}
