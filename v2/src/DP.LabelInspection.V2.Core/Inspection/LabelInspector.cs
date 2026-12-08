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
            ? recipe.Zones.Where(z => z.Kind != EZoneKind.Color).Select(z => z.Rect).ToList()
            : recipe.Zones.Where(z => z.Kind == EZoneKind.Ignore).Select(z => z.Rect).ToList();
        return new AutoZoner().Propose(image, exclusions, recipe.AutoZoning, _engines, cancellationToken);
    }

    /// <summary>可选的几何矫正（透视 / 柱面）放在最前面：之后的全部检测都在矫正后的图上做，报告坐标也在矫正后的图上。</summary>
    private async Task<InspectionReport> InspectCoreAsync(InspectionRequest request, CancellationToken ct)
    {
        RectifySettings rs = request.Recipe.Rectify;
        if (rs.Mode == ERectifyMode.None || request.AlreadyRectified)
        {
            return await InspectNormalizedAsync(request, ct).ConfigureAwait(false);
        }

        var watch = Stopwatch.StartNew();
        Geometry.RectifyResult rr;
        try
        {
            rr = Geometry.Rectifier.Apply(request.Image, request.Color, rs);
        }
        catch (Exception ex)
        {
            rr = new Geometry.RectifyResult { Message = $"矫正异常：{ex.GetType().Name}: {ex.Message}" };
        }

        double ms = Math.Round(watch.Elapsed.TotalMilliseconds, 1);
        if (!rr.Ok)
        {
            var failed = new InspectionReport
            {
                RecipeName = request.Recipe.Name,
                ZoningMode = request.Recipe.ZoningMode,
                JobId = request.Job?.JobId,
                ImageWidth = request.Image.Width,
                ImageHeight = request.Image.Height,
                Rectification = rs.Mode.ToString(),
            };
            failed.Findings.Add(new Finding("rectify_failed", EVerdict.Fail, rr.Message));
            failed.Timings["几何/矫正"] = ms;
            failed.ElapsedMs = ms;
            failed.ComputeVerdict();
            return failed;
        }

        var rectified = new InspectionRequest(rr.Gray!, request.Recipe, request.Job) { Color = rr.Color, AlreadyRectified = true };
        InspectionReport rep = await InspectNormalizedAsync(rectified, ct).ConfigureAwait(false);
        rep.Rectification = rs.Mode.ToString();
        rep.RectifyCorners = rr.Corners.SelectMany(c => new[] { Math.Round(c.X, 1), Math.Round(c.Y, 1) }).ToArray();
        rep.Timings = new Dictionary<string, double> { ["几何/矫正"] = ms }.Concat(rep.Timings).ToDictionary(kv => kv.Key, kv => kv.Value);
        rep.ElapsedMs = Math.Round(rep.ElapsedMs + ms, 1);
        return rep;
    }

    private async Task<InspectionReport> InspectNormalizedAsync(InspectionRequest request, CancellationToken ct)
    {
        InspectionRecipe r = request.Recipe;
        if (r.ZoningMode != EZoningMode.Auto || r.LabelModel != null || !(r.AutoZoning.DetectOrientation || r.AutoZoning.Deskew))
        {
            return await InspectOnceAsync(request, ct).ConfigureAwait(false);
        }

        // 几何归一：先按文字行判断横/竖并旋正，再纠正小角度倾斜；检测在归一后的图上做，坐标换算回原图。
        // 文字行分不出正反：用读到的码的方向判断是否倒置，倒置则转 180° 重检一次。
        // 同一现场的摆放方向通常固定，记住上次的结果优先尝试，稳定后不再重检。
        GrayImage original = request.Image;
        var geometryWatch = Stopwatch.StartNew();
        var geometryTimings = new Dictionary<string, double>();
        void Lap(string stage)
        {
            geometryTimings[stage] = Math.Round(geometryWatch.Elapsed.TotalMilliseconds, 1);
            geometryWatch.Restart();
        }

        LabelRegion? paper0 = null;
        bool vertical = false;
        try
        {
            paper0 = r.AutoZoning.DetectLabelRegion ? LabelRegionFinder.Find(original) : null;
            Lap("几何/纸面定位");
            vertical = r.AutoZoning.DetectOrientation && TextOrientation.IsVertical(original, paper0);
            Lap("几何/横竖判断");
        }
        catch (Exception)
        {
            paper0 = null;
            vertical = false;
        }

        int turns = r.AutoZoning.DetectOrientation ? (vertical ? _preferredTurns[1] : _preferredTurns[0]) : 0;
        InspectionReport rep = await InspectGeometryAsync(request, paper0, turns, geometryTimings, ct).ConfigureAwait(false);
        if (r.AutoZoning.DetectOrientation && rep.UpsideDown == true)
        {
            int flipped = (turns + 2) % 4;
            InspectionReport again = await InspectGeometryAsync(request, paper0, flipped, geometryTimings, ct).ConfigureAwait(false);
            // 转过来后码的方向应当变正；否则（码本身印反、读码异常）保留第一次的结果。
            if (again.UpsideDown != true)
            {
                again.ElapsedMs = Math.Round(again.ElapsedMs + rep.ElapsedMs, 1);
                again.Timings["几何/倒置重检(前一次)"] = rep.ElapsedMs;
                rep = again;
                turns = flipped;
            }
        }

        if (r.AutoZoning.DetectOrientation && rep.UpsideDown != null)
        {
            _preferredTurns[turns % 2] = turns;
        }

        return rep;
    }

    /// <summary>按给定 90° 倍数旋正 + 小角度纠偏后检测一次，结果坐标换回原图。</summary>
    private async Task<InspectionReport> InspectGeometryAsync(InspectionRequest request, LabelRegion? paper0, int turns, Dictionary<string, double> geometryTimings, CancellationToken ct)
    {
        InspectionRecipe r = request.Recipe;
        GrayImage original = request.Image;
        int ow = original.Width;
        int oh = original.Height;
        var watch = Stopwatch.StartNew();
        var timings = new Dictionary<string, double>(geometryTimings);
        void Lap(string stage)
        {
            timings[stage] = Math.Round(watch.Elapsed.TotalMilliseconds, 1);
            watch.Restart();
        }

        GrayImage work = original;
        double skew = 0;
        LabelRegion? paper = paper0;
        try
        {
            if (turns != 0)
            {
                work = ImageOps.RotateQuarter(original, turns);
                // 纸面不重新定位：把原图上找到的纸面按同样的旋转映射过来。
                paper = paper0?.Transformed(work.Width, work.Height, ImageOps.RotateRect(paper0.Bounds, turns, ow, oh), (x, y) => ImageOps.UnrotatePoint(x, y, turns, ow, oh));
                Lap("几何/旋正");
            }

            if (r.AutoZoning.Deskew)
            {
                skew = SkewEstimator.Estimate(work, paper);
                Lap("几何/倾斜估计");
                if (Math.Abs(skew) >= MinDeskewDegrees)
                {
                    work = ImageOps.Deskew(work, skew);
                    if (paper != null)
                    {
                        double c = Math.Cos(skew * Math.PI / 180);
                        double s = Math.Sin(skew * Math.PI / 180);
                        double cx = work.Width / 2.0;
                        double cy = work.Height / 2.0;
                        ImageRect bounds = ImageOps.UndeskewRect(paper.Bounds, -skew, work.Width, work.Height);
                        paper = paper.Transformed(work.Width, work.Height, bounds, (x, y) =>
                        {
                            double dx = x - cx;
                            double dy = y - cy;
                            return ((int)Math.Round(c * dx - s * dy + cx), (int)Math.Round(s * dx + c * dy + cy));
                        });
                    }

                    Lap("几何/纠偏重采样");
                }
                else
                {
                    skew = 0;
                }
            }
        }
        catch (Exception)
        {
            work = original;
            turns = 0;
            skew = 0;
            paper = paper0;
        }

        double geometryMs = timings.Values.Sum();
        var readings = new List<BarcodeReading>();
        InspectionReport rep = await InspectOnceAsync(new InspectionRequest(work, r, request.Job) { KnownLabelRegion = paper, CapturedReadings = readings }, ct).ConfigureAwait(false);
        rep.UpsideDown = CodeOrientation.IsUpsideDown(readings);
        if (turns != 0 || skew != 0)
        {
            int ww = work.Width;
            int wh = work.Height;
            double sk = skew;
            int t = turns;
            MapReport(rep, x =>
            {
                ImageRect m = sk != 0 ? ImageOps.UndeskewRect(x, sk, ww, wh) : x;
                return t != 0 ? ImageOps.UnrotateRect(m, t, ow, oh).ClampTo(ow, oh) : m;
            });
            rep.Rotation = turns * 90;
            rep.Skew = skew;
            rep.ImageWidth = ow;
            rep.ImageHeight = oh;
        }

        rep.Timings = timings.Concat(rep.Timings).ToDictionary(kv => kv.Key, kv => kv.Value);
        rep.ElapsedMs = Math.Round(rep.ElapsedMs + geometryMs, 1);
        return rep;
    }

    /// <summary>
    /// 每个方向轴（0＝文字横排，1＝竖排）上次确认的旋转（0/2 或 1/3 个 90°）。
    /// 同一台设备的摆放方向基本固定：优先尝试上次的方向，只有判断为倒置时才多检一次。
    /// </summary>
    private readonly int[] _preferredTurns = { 0, 1 };

    /// <summary>小于该角度的倾斜不纠正（插值本身会让边缘变软，得不偿失）。</summary>
    private const double MinDeskewDegrees = 0.3;

    private static void MapReport(InspectionReport report, Func<ImageRect, ImageRect> map)
    {
        void MapFindings(List<Finding> findings)
        {
            foreach (Finding f in findings)
            {
                if (f.Rect is ImageRect fr)
                {
                    f.Rect = map(fr);
                }
            }
        }

        if (report.LabelRegion is ImageRect lr)
        {
            report.LabelRegion = map(lr);
        }

        MapFindings(report.Findings);
        foreach (ZoneResult z in report.Zones)
        {
            z.Rect = map(z.Rect);
            MapFindings(z.Findings);
            if (z.Recognition != null)
            {
                foreach (TextLineReading line in z.Recognition.Lines)
                {
                    line.Rect = map(line.Rect);
                }
            }
        }
    }

    private async Task<InspectionReport> InspectOnceAsync(InspectionRequest request, CancellationToken ct)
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

            var lap = Stopwatch.StartNew();
            void Mark(string stage)
            {
                report.Timings[stage] = Math.Round(lap.Elapsed.TotalMilliseconds, 1);
                lap.Restart();
            }

            report.ImageQuality = ImageQualityAnalyzer.Analyze(image);
            if (!report.ImageQuality.Adequate)
            {
                report.Findings.Add(new Finding("image_poor", recipe.Policy.PoorImage, $"整图对比度 {report.ImageQuality.Contrast:F0}% 过低，检查光源/曝光"));
            }

            if (report.ImageQuality.Noisy)
            {
                report.Findings.Add(new Finding("image_noisy", recipe.Policy.PoorImage, $"图像噪声大（σ≈{report.ImageQuality.Noise:F0} 灰度级），读码/文字评级可能受影响：检查相机增益、曝光时间与光源亮度"));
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

            Mark("成像质量/锚点");

            // 纸面定位 + 纸面亮度：自动分区只在纸面内进行；未标定时按纸面亮度归一化反射率，适应不同曝光与相机。
            LabelRegion? paper = request.KnownLabelRegion
                ?? (recipe.AutoZoning.DetectLabelRegion || recipe.Grading.NormalizeToPaper ? LabelRegionFinder.Find(image) : null);
            report.LabelRegion = paper?.Bounds;
            GradingProfile grading = recipe.Grading;
            if (!grading.Calibration.Enabled && grading.NormalizeToPaper)
            {
                int[] hist = Thresholding.Histogram(image, paper?.Bounds ?? image.Bounds);
                double paperGray = Thresholding.Percentile(hist, 0.90);
                grading = grading.ForPaperLevel(paperGray);
                report.PaperGray = grading == recipe.Grading ? null : paperGray;
            }

            Mark("纸面定位");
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
                    ? recipe.Zones.Where(z => z.Kind != EZoneKind.Color).Select(z => z.Rect.Offset(report.OffsetX, report.OffsetY)).ToList()
                    : recipe.Zones.Where(z => z.Kind == EZoneKind.Ignore).Select(z => z.Rect).ToList();
                AutoZoningResult auto = new AutoZoner().Propose(image, exclusions, recipe.AutoZoning, _engines, ct, paper);
                foreach (KeyValuePair<string, double> t in auto.Timings)
                {
                    report.Timings["自动分区/" + t.Key] = t.Value;
                }

                Mark("自动分区");
                zones.AddRange(auto.Zones);
                foreach (var kv in auto.Readings)
                {
                    cache[kv.Key] = kv.Value;
                }

                request.CapturedReadings?.AddRange(auto.Readings.Values);

                hri.AddRange(auto.HumanReadableLinks);
                report.Findings.AddRange(auto.Findings);
                if (auto.Zones.Count == 0 && recipe.ZoningMode == EZoningMode.Auto)
                {
                    report.Findings.Add(new Finding("auto_no_objects", EVerdict.Fail, "自动分区未发现任何内容（空白标签或未拍到标签）"));
                }
            }

            // 颜色区：彩色图与灰度图必须像素对应；纸面白只算一次，所有颜色区共用。
            ColorImage? color = request.Color;
            (double R, double G, double B)? white = null;
            if (zones.Any(z => z.Kind == EZoneKind.Color) && color != null)
            {
                if (color.Width != image.Width || color.Height != image.Height)
                {
                    report.Findings.Add(new Finding("color_image_mismatch", EVerdict.Error, $"彩色图 {color.Width}x{color.Height} 与灰度图 {image.Width}x{image.Height} 尺寸不一致，颜色区无法检测"));
                    color = null;
                }
                else
                {
                    white = ColorChecker.PaperWhite(color, paper?.Bounds);
                }

                Mark("颜色/纸面白");
            }

            report.Zones = await ProcessZonesAsync(image, zones, cache, recipe, grading, ct, color, white).ConfigureAwait(false);
            Mark("区域识别与评级");
            AttributeImagingProblems(image, paper, recipe, report);
            Mark("成像问题归因");
            if (recipe.LabelModel != null)
            {
                // 可变内容（码、码的人读文字、绑定了下发数据的区域）每张不同，由读码/绑定/质量评分负责，不参与整标比对。
                var boundIds = new HashSet<string>(recipe.Bindings.Select(b => b.TargetZoneId ?? "").Where(id => id.Length > 0));
                var hriIds = new HashSet<string>(hri.Select(h => h.Item1));
                List<ImageRect> variable = report.Zones
                    .Where(z => z.Kind is EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix || boundIds.Contains(z.ZoneId) || hriIds.Contains(z.ZoneId))
                    .Select(z => z.Rect.Inflate(6, 6))
                    .ToList();
                report.Zones.Add(CompareWithGoodLabels(image, recipe, grading, paper, variable));
                Mark("整标良品比对");
            }

            BindingEvaluator.Evaluate(recipe, recipe.Bindings, hri, report.Zones, request.Job, report);
            Mark("数据绑定");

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

    /// <summary>
    /// 成像问题与印刷问题分开：局部反光处的区域、以及整图对比度不足/噪声过大时的评级不合格，
    /// 降为“成像差，需人工确认”（Policy.PoorImage），并在发现里注明原因，避免把相机/光源问题判成印刷不良。
    /// </summary>
    private static void AttributeImagingProblems(GrayImage image, LabelRegion? paper, InspectionRecipe recipe, InspectionReport report)
    {
        EVerdict poor = recipe.Policy.PoorImage;
        List<ImageRect> glare = GlareDetector.Find(image, paper);
        foreach (ImageRect g in glare)
        {
            report.Findings.Add(new Finding("image_glare", poor, "局部反光/过曝：该处印刷内容被洗白，检查光源角度或加偏振/漫射", g));
        }

        bool globalPoor = report.ImageQuality is { } iq && (!iq.Adequate || iq.Noisy);
        if (poor >= EVerdict.Fail || (!globalPoor && glare.Count == 0))
        {
            return;
        }

        foreach (ZoneResult z in report.Zones)
        {
            bool inGlare = glare.Any(g => g.Intersect(z.Rect).Area > 0.02 * z.Rect.Area);
            bool changed = false;
            foreach (Finding f in z.Findings.Where(f => f.Verdict == EVerdict.Fail))
            {
                if (inGlare)
                {
                    f.Verdict = poor;
                    f.Message += "（该区域有反光，可能是成像问题）";
                    changed = true;
                }
                else if (globalPoor && f.Code == "quality_below_min")
                {
                    f.Verdict = poor;
                    f.Message += "（整图成像差，评级仅供参考）";
                    changed = true;
                }
            }

            if (changed)
            {
                z.ComputeVerdict();
            }
        }
    }

    private static ZoneResult CompareWithGoodLabels(GrayImage image, InspectionRecipe recipe, GradingProfile grading, LabelRegion? paper, IReadOnlyList<ImageRect> variable)
    {
        var zr = new ZoneResult
        {
            ZoneId = "label-model",
            Name = "整标良品比对",
            Kind = EZoneKind.Graphic,
            Origin = EZoneOrigin.Auto,
            Tasks = EZoneTasks.Grade,
            Rect = recipe.LabelModelRect,
        };
        try
        {
            QualityMetric metric = new Anomaly.AnomalyDetector(grading).Detect(image, recipe.LabelModelRect, recipe.LabelModel!, zr.Findings, paper, variable);
            zr.Quality = new QualityResult { Method = "整标良品统计比对" };
            zr.Quality.AddAndRecompute(metric);
        }
        catch (Exception ex)
        {
            zr.Add(new Finding("label_model_failed", EVerdict.Error, "整标良品比对失败：" + ex.Message));
        }

        zr.ComputeVerdict();
        return zr;
    }

    private async Task<List<ZoneResult>> ProcessZonesAsync(GrayImage image, List<Zone> zones, Dictionary<string, BarcodeReading> cache, InspectionRecipe recipe, GradingProfile grading, CancellationToken ct, ColorImage? color = null, (double R, double G, double B)? white = null)
    {
        InspectionPolicy policy = recipe.Policy;
        var processor = new ZoneProcessor(_engines, policy, grading) { Color = color, PaperWhite = white };
        var results = new ZoneResult[zones.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, policy.MaxParallelZones), CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, zones.Count), options, async (i, token) =>
        {
            Zone zone = zones[i];
            cache.TryGetValue(zone.Id, out BarcodeReading? cached);
            var sw = Stopwatch.StartNew();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            ImageRect[] neighbors = zones.Where(z => !ReferenceEquals(z, zone) && z.Kind is not (EZoneKind.Ignore or EZoneKind.Color) && z.Rect.Intersect(zone.Rect).Area == 0).Select(z => z.Rect).ToArray();
            Task<ZoneResult> work = Task.Run(() => processor.Process(image, zone, cached, cts.Token, neighbors), cts.Token);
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
