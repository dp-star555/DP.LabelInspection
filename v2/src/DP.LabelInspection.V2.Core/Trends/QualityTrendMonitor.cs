using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Trends;

/// <summary>
/// 打印质量趋势监控：按“配方 + 区域 + 参数”记录每张标签的等级，与开机（或重置）后前 N 张建立的基线比较，
/// 在标签还合格时提前提醒“质量在往下走”，例如色带将尽、打印头脏污、走纸打滑。
/// 预警不改变本张标签的判定。成像有问题的图（噪声、反光、对比度过低）不计入，避免把相机问题当成打印退化。
/// 同一实例应在一条产线（一个节点）上连续使用；可选把状态存到目录，重启后接着用原来的基线。
/// </summary>
public sealed class QualityTrendMonitor
{
    private readonly object _gate = new();
    private readonly string? _directory;
    private readonly Dictionary<string, RecipeState> _recipes = new(StringComparer.Ordinal);

    /// <param name="directory">状态保存目录；null 表示只在内存中保存。</param>
    public QualityTrendMonitor(string? directory = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
    }

    /// <summary>每观察多少张保存一次状态。</summary>
    public int SaveEvery { get; init; } = 10;

    /// <summary>最近一次保存失败的原因（成功为 null）。保存失败不影响检测。</summary>
    public string? LastSaveError { get; private set; }

    /// <summary>
    /// 记录一张标签并返回当前处于预警状态的项目（同时写入 <see cref="InspectionReport.TrendAlerts"/>）。
    /// 新出现的预警 <see cref="TrendAlert.IsNew"/> 为 true。
    /// </summary>
    public IReadOnlyList<TrendAlert> Observe(InspectionReport report, InspectionRecipe recipe)
    {
        TrendSettings settings = recipe.Trend;
        if (!settings.Enabled)
        {
            report.TrendAlerts = new List<TrendAlert>();
            return report.TrendAlerts;
        }

        lock (_gate)
        {
            RecipeState state = Load(recipe.Name);
            var alerts = new List<TrendAlert>();
            if (HasImagingProblem(report))
            {
                state.Skipped++;
                alerts.AddRange(state.Active.Values.Select(a => a.Copy(isNew: false)));
                report.TrendAlerts = alerts;
                return alerts;
            }

            state.Observed++;
            var zoneById = recipe.Zones.ToDictionary(z => z.Id, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ZoneResult z in report.Zones)
            {
                if (z.Quality == null || z.Verdict == EVerdict.Error)
                {
                    continue;
                }

                string zoneKey = ZoneKey(z, report);
                double limit = LowerBound(zoneById.TryGetValue(z.ZoneId, out Zone? zone) ? zone.Options.MinGrade : recipe.AutoZoning.DefaultMinGrade);
                foreach ((string metricKey, string metricName, double value, ESeriesKind kind) in Samples(z, recipe.Grading))
                {
                    string key = zoneKey + "|" + metricKey;
                    seen.Add(key);
                    if (!state.Series.TryGetValue(key, out SeriesState? s))
                    {
                        s = new SeriesState { Kind = kind };
                        state.Series[key] = s;
                    }

                    s.Add(value, settings);
                    TrendAlert? alert = Evaluate(s, settings, limit, metricKey, kind);
                    string alertKey = key;
                    if (alert == null)
                    {
                        state.Active.Remove(alertKey);
                        continue;
                    }

                    alert.ZoneId = z.ZoneId;
                    alert.ZoneName = string.IsNullOrEmpty(z.Name) ? z.ZoneId : z.Name;
                    alert.MetricKey = metricKey;
                    alert.MetricName = metricName;
                    alert.Hint = Hint(metricKey);
                    alert.Message = $"{alert.ZoneName}·{metricName}：{alert.Message}";
                    bool isNew = !state.Active.TryGetValue(alertKey, out TrendAlert? prev) || prev.Kind != alert.Kind;
                    alert.IsNew = isNew;
                    state.Active[alertKey] = alert;
                    alerts.Add(alert);
                }
            }

            // 本张没有出现的区域（例如区域被删掉）不再保持预警。
            foreach (string k in state.Active.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                state.Active.Remove(k);
            }

            if (_directory != null && state.Observed % Math.Max(1, SaveEvery) == 0)
            {
                Save(recipe.Name, state);
            }

            report.TrendAlerts = alerts;
            return alerts;
        }
    }

    /// <summary>某配方的趋势概况（界面显示：已记录张数、基线是否建立、当前预警数）。</summary>
    public TrendSummary Summary(InspectionRecipe recipe)
    {
        lock (_gate)
        {
            RecipeState s = Load(recipe.Name);
            int need = recipe.Trend.BaselineCount;
            int baseline = s.Series.Count == 0 ? 0 : s.Series.Values.Max(v => v.Baseline.Count);
            return new TrendSummary(s.Observed, s.Skipped, Math.Min(baseline, need), need, s.Active.Count);
        }
    }

    /// <summary>重新建立基线（换打印机、换色带型号、改配方后）。</summary>
    public void Reset(string recipeName)
    {
        lock (_gate)
        {
            _recipes[recipeName] = new RecipeState();
            if (_directory != null)
            {
                try
                {
                    File.Delete(PathFor(recipeName));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>立即保存所有配方的状态。</summary>
    public void Flush()
    {
        lock (_gate)
        {
            foreach ((string name, RecipeState state) in _recipes)
            {
                Save(name, state);
            }
        }
    }

    private static bool HasImagingProblem(InspectionReport report)
    {
        return report.Findings.Any(f => f.Code.StartsWith("image_", StringComparison.Ordinal) && f.Verdict >= EVerdict.Review);
    }

    /// <summary>
    /// 区域键：人工区用区域 Id；自动区每张图重新分区、Id 不固定，用“类型 + 所在位置（按图像 5% 网格）”。
    /// </summary>
    private static string ZoneKey(ZoneResult z, InspectionReport report)
    {
        if (z.Origin != EZoneOrigin.Auto)
        {
            return z.ZoneId;
        }

        int gx = report.ImageWidth > 0 ? (int)(z.Rect.CenterX * 20 / report.ImageWidth) : (int)(z.Rect.CenterX / 50);
        int gy = report.ImageHeight > 0 ? (int)(z.Rect.CenterY * 20 / report.ImageHeight) : (int)(z.Rect.CenterY / 50);
        return $"auto:{z.Kind}@{gx},{gy}";
    }

    /// <summary>等级下限：C 级要求综合分 ≥ 1.5。</summary>
    private static double LowerBound(EGrade grade)
    {
        return grade == EGrade.F ? 0 : (int)grade - 0.5;
    }

    private static IEnumerable<(string Key, string Name, double Value, ESeriesKind Kind)> Samples(ZoneResult z, GradingProfile grading)
    {
        yield return ("_overall", "综合等级", z.Quality!.Grade, ESeriesKind.Grade);
        foreach (QualityMetric m in z.Quality.Metrics)
        {
            if (!m.Applicable)
            {
                continue;
            }

            if (m.Informational)
            {
                if (m.Key == "symbol_aspect")
                {
                    yield return (m.Key, m.Name, m.Value, ESeriesKind.Relative);
                }
                else if (m.Key == "print_growth")
                {
                    yield return (m.Key, m.Name, m.Value, ESeriesKind.Absolute);
                }

                continue;
            }

            // ISO 参数的等级是离散的（A/B/C/D 跳变），用阈值表换算成连续等级，才看得出缓慢下滑。
            GradingEntry? entry = GradingCatalog.Entries.FirstOrDefault(e => e.MetricKey == m.Key && e.Applies(z.Kind));
            double g = entry != null ? entry.Get(grading).Continuous(m.Value) : m.Grade;
            yield return (m.Key, m.Name, g, ESeriesKind.Grade);
        }
    }

    private static TrendAlert? Evaluate(SeriesState s, TrendSettings t, double limit, string metricKey, ESeriesKind kind)
    {
        if (s.Baseline.Count < t.BaselineCount || s.Recent.Count < t.Window)
        {
            return null;
        }

        double baseline = s.Baseline.Average();
        double current = s.Recent.Skip(s.Recent.Count - t.Window).Average();
        int n = s.Recent.Count;
        if (kind == ESeriesKind.Relative)
        {
            double rel = baseline == 0 ? 0 : current / baseline - 1;
            if (Math.Abs(rel) >= t.AspectDrift)
            {
                return new TrendAlert { Kind = ETrendAlertKind.Drift, Baseline = baseline, Current = current, Samples = n, Message = $"比基线{(rel < 0 ? "变小" : "变大")} {Math.Abs(rel):P1}（基线 {baseline:F3}，最近 {current:F3}）" };
            }

            return null;
        }

        if (kind == ESeriesKind.Absolute)
        {
            double d = current - baseline;
            if (Math.Abs(d) >= t.GrowthDrift)
            {
                return new TrendAlert { Kind = ETrendAlertKind.Drift, Baseline = baseline, Current = current, Samples = n, Message = $"比基线{(d < 0 ? "减少" : "增加")} {Math.Abs(d):F2}（基线 {baseline:F2}，最近 {current:F2}）" };
            }

            return null;
        }

        double drop = baseline - current;
        bool overall = metricKey == "_overall";
        if (overall && current < limit + t.LimitMargin && baseline >= limit + t.LimitMargin)
        {
            return new TrendAlert { Kind = ETrendAlertKind.NearLimit, Baseline = baseline, Current = current, Samples = n, Message = $"最近 {t.Window} 张平均 {Letter(current)}（{current:F2}），已接近下限 {Letter(limit + 0.5)}（基线 {baseline:F2}）" };
        }

        if (drop >= t.DropGrades)
        {
            return new TrendAlert { Kind = ETrendAlertKind.Drop, Baseline = baseline, Current = current, Samples = n, Message = $"比基线下降 {drop:F2} 级（基线 {baseline:F2}，最近 {t.Window} 张平均 {current:F2}）" };
        }

        if (overall && current > limit && TrySlope(s.Recent, out double slope, out double tStat) && slope < 0 && tStat <= -3 && drop >= t.DropGrades / 3)
        {
            // 窗口短、噪声大时斜率估计偏陡，直接外推会把"几千张后"报成"一百多张后"。
            // 用斜率置信区间靠平缓的一端（slope + 2·se）外推：预测张数只会偏多不会偏少，宁可晚报也不谎报。
            double se = slope / tStat;
            double conservative = slope + 2 * Math.Abs(se);
            if (conservative >= 0)
            {
                return null;
            }

            double labels = (current - limit) / -conservative;
            if (labels <= t.ForecastLabels)
            {
                // 下滑常常越来越快（墨色变淡到一定程度后等级掉得更快），点估计只作参考，消息里给出区间。
                double soonest = (current - limit) / -(slope - 2 * Math.Abs(se));
                double likely = (current - limit) / -slope;
                return new TrendAlert { Kind = ETrendAlertKind.Forecast, Baseline = baseline, Current = current, Samples = n, LabelsToLimit = Math.Round(likely), Message = $"持续下滑，按当前趋势约 {soonest:F0}–{labels:F0} 张后低于 {Letter(limit + 0.5)}（最近平均 {current:F2}），下滑可能加速，尽早处理" };
            }
        }

        return null;
    }

    private static string Letter(double grade)
    {
        return GradeScale.ToLetter(grade).ToString();
    }

    /// <summary>最小二乘斜率（每张）与其 t 值。</summary>
    private static bool TrySlope(IReadOnlyList<double> y, out double slope, out double tStat)
    {
        slope = 0;
        tStat = 0;
        int n = y.Count;
        if (n < 8)
        {
            return false;
        }

        double mx = (n - 1) / 2.0;
        double my = y.Average();
        double sxx = 0;
        double sxy = 0;
        for (int i = 0; i < n; i++)
        {
            sxx += (i - mx) * (i - mx);
            sxy += (i - mx) * (y[i] - my);
        }

        slope = sxy / sxx;
        double sse = 0;
        for (int i = 0; i < n; i++)
        {
            double r = y[i] - (my + slope * (i - mx));
            sse += r * r;
        }

        double se = Math.Sqrt(sse / Math.Max(1, n - 2) / sxx);
        tStat = se < 1e-9 ? (slope < 0 ? double.NegativeInfinity : slope > 0 ? double.PositiveInfinity : 0) : slope / se;
        return true;
    }

    private static string? Hint(string metricKey)
    {
        return metricKey switch
        {
            "_overall" => "打印质量整体下降：检查色带/碳带余量、打印头清洁和打印浓度",
            "symbol_contrast" or "contrast" or "rmin_rmax" => "反差下降：色带/碳带将尽，或打印浓度、加热温度偏低，或换了纸张",
            "modulation" or "edge_contrast_min" => "边缘反差下降：打印头脏污或磨损、浓度不均",
            "defects" or "void_ratio" or "char_structure" or "glyph_difference" or "fixed_pattern_damage" => "缺陷增加：打印头断针或脏污、色带起皱",
            "decodability" or "axial_nonuniformity" or "grid_nonuniformity" or "width_deviation" or "symbol_aspect" => "尺寸失真：走纸打滑、步进不稳或打印分辨率设置改变",
            "print_growth" => "条宽变化：加热温度或打印速度改变",
            "quiet_zone" => "静区变小：标签或打印位置偏移",
            "edge_sharpness" => "边缘变模糊：加热过高或打印速度过快",
            "stroke_variation" => "笔画粗细不均：打印头局部老化",
            "spots" => "杂点增多：色带或纸面污染",
            "ocr_confidence" => "识别置信度下降：字符变形或变淡",
            _ => null,
        };
    }

    private RecipeState Load(string recipeName)
    {
        if (_recipes.TryGetValue(recipeName, out RecipeState? s))
        {
            return s;
        }

        s = new RecipeState();
        if (_directory != null)
        {
            try
            {
                string path = PathFor(recipeName);
                if (File.Exists(path))
                {
                    s = JsonSerializer.Deserialize<RecipeState>(File.ReadAllText(path), JsonOptions.Default) ?? new RecipeState();
                    s.Active.Clear();
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                s = new RecipeState();
            }
        }

        _recipes[recipeName] = s;
        return s;
    }

    private void Save(string recipeName, RecipeState state)
    {
        if (_directory == null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            string path = PathFor(recipeName);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions.Default));
            File.Move(tmp, path, true);
            LastSaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastSaveError = ex.Message;
        }
    }

    private string PathFor(string recipeName)
    {
        var sb = new StringBuilder();
        foreach (char c in recipeName)
        {
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c == '/' || c == '\\' ? '_' : c);
        }

        return Path.Combine(_directory!, (sb.Length == 0 ? "recipe" : sb.ToString()) + ".trend.json");
    }

    internal enum ESeriesKind
    {
        /// <summary>0–4 等级，越大越好。</summary>
        Grade,

        /// <summary>原始值，按相对基线的比例漂移判断（宽高比）。</summary>
        Relative,

        /// <summary>原始值，按与基线的绝对差判断（印刷增益）。</summary>
        Absolute,
    }

    internal sealed class SeriesState
    {
        public ESeriesKind Kind { get; set; }

        public List<double> Baseline { get; set; } = new();

        /// <summary>最近的样本（最多 3 个窗口长，用于均值和斜率）。</summary>
        public List<double> Recent { get; set; } = new();

        public void Add(double value, TrendSettings t)
        {
            if (Baseline.Count < t.BaselineCount)
            {
                Baseline.Add(value);
                return;
            }

            Recent.Add(value);
            int max = Math.Max(t.Window, 3 * t.Window);
            if (Recent.Count > max)
            {
                Recent.RemoveRange(0, Recent.Count - max);
            }
        }
    }

    internal sealed class RecipeState
    {
        public int Observed { get; set; }

        public int Skipped { get; set; }

        public Dictionary<string, SeriesState> Series { get; set; } = new(StringComparer.Ordinal);

        [System.Text.Json.Serialization.JsonIgnore]
        public Dictionary<string, TrendAlert> Active { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>趋势概况。</summary>
public sealed record TrendSummary(int Observed, int Skipped, int BaselineSamples, int BaselineNeeded, int ActiveAlerts)
{
    public bool BaselineReady
    {
        get { return BaselineSamples >= BaselineNeeded; }
    }

    public override string ToString()
    {
        return BaselineReady
            ? $"趋势：已记录 {Observed} 张（跳过成像问题 {Skipped} 张），当前预警 {ActiveAlerts} 项"
            : $"趋势：正在建立基线 {BaselineSamples}/{BaselineNeeded} 张";
    }
}
