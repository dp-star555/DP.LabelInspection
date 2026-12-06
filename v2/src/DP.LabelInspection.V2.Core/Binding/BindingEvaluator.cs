using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Binding;

/// <summary>
/// 数据绑定校验。在所有区域识别完成后统一执行（区域之间无执行顺序依赖，不会循环）。
/// - 指定目标区域：直接比较。
/// - 未指定目标（自动绑定）：在候选区域中按内容相似度全局贪心配对，每个区域最多被一个字段占用
///   （配置了提取正则的绑定可共享区域，例如一个 GS1 码里含多个字段）。
/// - 人读文字(HRI)关联：文字读数与条码内容交叉校验。
/// 结论规则：完全一致 = Pass；有相似但不一致 = Fail（疑似印错）；读数不可靠导致的不一致 = Review；
/// 找不到 = Fail（漏印/未检出）；下发数据缺失按策略处理。
/// </summary>
public static class BindingEvaluator
{
    public static void Evaluate(
        InspectionRecipe recipe,
        IReadOnlyList<FieldBinding> bindings,
        IReadOnlyList<(string TextZoneId, string CodeZoneId)> hriLinks,
        IReadOnlyList<ZoneResult> zones,
        JobData? job,
        InspectionReport report
    )
    {
        var byId = zones.ToDictionary(z => z.ZoneId, StringComparer.Ordinal);
        var autoBindings = new List<(FieldBinding binding, string expected)>();

        foreach (FieldBinding b in bindings)
        {
            var br = new BindingResult
            {
                BindingName = b.DisplayName,
                Source = (b.Source == EBindingSource.Job ? "job:" : "zone:") + b.SourceKey,
                ZoneId = b.TargetZoneId,
            };

            string? expected = ResolveExpected(b, job, byId, recipe.Policy, br);
            if (expected == null)
            {
                report.Bindings.Add(br);
                continue;
            }

            br.Expected = expected;
            if (string.IsNullOrEmpty(b.TargetZoneId))
            {
                autoBindings.Add((b, expected));
                continue;
            }

            if (!byId.TryGetValue(b.TargetZoneId, out ZoneResult? target))
            {
                Set(br, EVerdict.Error, "binding_target_missing", $"目标区域 {b.TargetZoneId} 不存在");
                report.Bindings.Add(br);
                continue;
            }

            CompareToZone(b, expected, target, br, autoAssigned: false);
            report.Bindings.Add(br);
        }

        AssignAutomatically(autoBindings, zones, recipe.Policy.AutoBindMinSimilarity, report);

        foreach ((string textId, string codeId) in hriLinks)
        {
            if (!byId.TryGetValue(textId, out ZoneResult? text) || !byId.TryGetValue(codeId, out ZoneResult? code))
            {
                continue;
            }

            var br = new BindingResult { BindingName = $"人读文字 {text.Name} ↔ {code.Name}", Source = "zone:" + codeId, ZoneId = textId, AutoAssigned = true };
            if (code.Recognition == null || !code.Recognition.Reliable || text.Recognition == null)
            {
                Set(br, EVerdict.Review, "hri_unverified", "条码或人读文字未能可靠读取，无法交叉校验");
                report.Bindings.Add(br);
                continue;
            }

            string codeText = TextMatching.StripHri(code.Recognition.Text);
            string hri = TextMatching.StripHri(text.Recognition.Text);
            br.Expected = codeText;
            br.Actual = hri;
            br.Similarity = TextMatching.Similarity(codeText, hri, EMatchMode.Exact);
            if (br.Similarity >= 1)
            {
                Set(br, EVerdict.Pass, "hri_match", "人读文字与条码内容一致");
            }
            else if (br.Similarity < 0.5)
            {
                // 相差太大：大概率不是该条码的人读文字（例如条码旁的其他字段），不判错，只提示。
                Set(br, EVerdict.Pass, "hri_unrelated", "相邻文字与条码内容差异大，视为无关文字");
            }
            else
            {
                Set(br, text.Recognition.Reliable ? EVerdict.Fail : EVerdict.Review, "hri_mismatch", $"人读文字“{hri}”与条码“{codeText}”不一致");
            }

            report.Bindings.Add(br);
        }
    }

    private static string? ResolveExpected(FieldBinding b, JobData? job, Dictionary<string, ZoneResult> byId, InspectionPolicy policy, BindingResult br)
    {
        if (b.Source == EBindingSource.Job)
        {
            if (job == null)
            {
                Set(br, policy.MissingJobData, "job_data_missing", "本次检测没有下发数据");
                return null;
            }

            if (!job.Fields.TryGetValue(b.SourceKey, out string? value) || string.IsNullOrEmpty(value))
            {
                if (b.Optional)
                {
                    Set(br, EVerdict.Pass, "job_field_skipped", $"可选字段 {b.SourceKey} 未下发，已跳过");
                }
                else
                {
                    Set(br, EVerdict.Fail, "job_field_missing", $"下发数据缺少字段 {b.SourceKey}");
                }

                return null;
            }

            return value;
        }

        if (!byId.TryGetValue(b.SourceKey, out ZoneResult? src) || src.Recognition == null || string.IsNullOrEmpty(src.Recognition.Text))
        {
            Set(br, EVerdict.Review, "binding_source_unread", $"来源区域 {b.SourceKey} 无读数，无法交叉校验");
            return null;
        }

        if (!src.Recognition.Reliable)
        {
            Set(br, EVerdict.Review, "binding_source_unreliable", $"来源区域 {b.SourceKey} 读数不可靠，无法交叉校验");
            return null;
        }

        return src.Recognition.Text;
    }

    private static void CompareToZone(FieldBinding b, string expected, ZoneResult target, BindingResult br, bool autoAssigned)
    {
        br.ZoneId = target.ZoneId;
        br.AutoAssigned = autoAssigned;
        if (target.Recognition == null || string.IsNullOrEmpty(target.Recognition.Text))
        {
            Set(br, EVerdict.Fail, "binding_target_unread", $"区域 {target.Name} 没有读数");
            return;
        }

        string? actual = TextMatching.Extract(target.Recognition.Text, b.ExtractPattern);
        br.Actual = actual ?? target.Recognition.Text;
        if (actual == null)
        {
            Set(br, target.Recognition.Reliable ? EVerdict.Fail : EVerdict.Review, "binding_extract_failed", $"读数“{target.Recognition.Text}”中提取不到 {b.ExtractPattern}");
            return;
        }

        br.Similarity = TextMatching.Similarity(expected, actual, b.Match);
        if (br.Similarity >= 1)
        {
            Set(br, EVerdict.Pass, "binding_match", b.Source == EBindingSource.Job ? "与下发一致" : "与来源区域一致");
            return;
        }

        EVerdict v = target.Recognition.Reliable ? EVerdict.Fail : EVerdict.Review;
        Set(br, v, "binding_mismatch", $"不一致：期望“{expected}”，读到“{actual}”");
    }

    private static void AssignAutomatically(List<(FieldBinding binding, string expected)> autoBindings, IReadOnlyList<ZoneResult> zones, double minSimilarity, InspectionReport report)
    {
        if (autoBindings.Count == 0)
        {
            return;
        }

        var candidates = zones.Where(z => z.Recognition != null && !string.IsNullOrEmpty(z.Recognition.Text)).ToList();
        var pairs = new List<(int b, int z, double sim, string actual)>();
        for (int i = 0; i < autoBindings.Count; i++)
        {
            (FieldBinding fb, string expected) = autoBindings[i];
            for (int j = 0; j < candidates.Count; j++)
            {
                ZoneResult z = candidates[j];
                if (fb.ExpectedKind != EZoneKind.Auto && z.Kind != fb.ExpectedKind)
                {
                    continue;
                }

                // 多行文字逐行比较，取最相近的一行。
                IEnumerable<string> texts = z.Recognition!.Lines.Count > 1
                    ? z.Recognition.Lines.Select(l => l.Text).Append(z.Recognition.Text)
                    : new[] { z.Recognition.Text };
                foreach (string t in texts)
                {
                    string? actual = TextMatching.Extract(t, fb.ExtractPattern);
                    if (actual == null)
                    {
                        continue;
                    }

                    pairs.Add((i, j, TextMatching.Similarity(expected, actual, fb.Match), actual));
                }
            }
        }

        var bindingDone = new bool[autoBindings.Count];
        var zoneTaken = new bool[candidates.Count];
        var results = new BindingResult?[autoBindings.Count];
        foreach (var p in pairs.OrderByDescending(p => p.sim))
        {
            if (bindingDone[p.b] || p.sim < minSimilarity)
            {
                continue;
            }

            bool shareable = !string.IsNullOrEmpty(autoBindings[p.b].binding.ExtractPattern);
            if (zoneTaken[p.z] && !shareable)
            {
                continue;
            }

            bindingDone[p.b] = true;
            if (!shareable)
            {
                zoneTaken[p.z] = true;
            }

            (FieldBinding fb, string expected) = autoBindings[p.b];
            ZoneResult zone = candidates[p.z];
            var br = new BindingResult
            {
                BindingName = fb.DisplayName,
                Source = "job:" + fb.SourceKey,
                Expected = expected,
                Actual = p.actual,
                Similarity = p.sim,
                ZoneId = zone.ZoneId,
                AutoAssigned = true,
            };
            if (p.sim >= 1)
            {
                Set(br, EVerdict.Pass, "binding_match", $"自动匹配到 {zone.Name}，一致");
            }
            else
            {
                EVerdict v = zone.Recognition!.Reliable ? EVerdict.Fail : EVerdict.Review;
                Set(br, v, "binding_mismatch", $"最相近的是 {zone.Name}：期望“{expected}”，读到“{p.actual}”（相似度 {p.sim:P0}）");
            }

            results[p.b] = br;
        }

        for (int i = 0; i < autoBindings.Count; i++)
        {
            BindingResult? br = results[i];
            if (br == null)
            {
                (FieldBinding fb, string expected) = autoBindings[i];
                br = new BindingResult { BindingName = fb.DisplayName, Source = "job:" + fb.SourceKey, Expected = expected, AutoAssigned = true };
                double best = pairs.Where(p => p.b == i).Select(p => p.sim).DefaultIfEmpty(0).Max();
                Set(br, fb.Optional ? EVerdict.Review : EVerdict.Fail, "binding_not_found", $"标签上未找到下发内容“{expected}”（最高相似度 {best:P0}）");
            }

            report.Bindings.Add(br);
        }
    }

    private static void Set(BindingResult br, EVerdict v, string code, string message)
    {
        br.Verdict = v;
        br.Code = code;
        br.Message = message;
    }
}
