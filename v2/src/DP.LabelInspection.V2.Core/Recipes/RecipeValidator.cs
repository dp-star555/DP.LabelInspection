using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Recipes;

/// <summary>
/// 配方静态校验：在运行前发现配置冲突（例如关闭识别却配置期望值、绑定指向不存在的区域、正则无效、
/// 区域越界）。返回的错误会阻止检测，警告只提示。
/// </summary>
public static class RecipeValidator
{
    public static RecipeValidation Validate(InspectionRecipe recipe)
    {
        var v = new RecipeValidation();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Zone z in recipe.Zones)
        {
            string n = z.DisplayName;
            if (!ids.Add(z.Id))
            {
                v.Errors.Add($"区域ID重复: {z.Id}");
            }

            if (z.Rect.Width < 4 || z.Rect.Height < 4)
            {
                v.Errors.Add($"区域 {n} 尺寸过小: {z.Rect}");
            }

            if (recipe.ImageWidth > 0 && recipe.ImageHeight > 0)
            {
                if (z.Rect.X < 0 || z.Rect.Y < 0 || z.Rect.Right > recipe.ImageWidth || z.Rect.Bottom > recipe.ImageHeight)
                {
                    v.Errors.Add($"区域 {n} 超出图像范围 {recipe.ImageWidth}x{recipe.ImageHeight}: {z.Rect}");
                }
            }

            if (z.Kind == EZoneKind.Ignore)
            {
                continue;
            }

            if (z.Tasks == EZoneTasks.None)
            {
                v.Errors.Add($"区域 {n} 未启用任何检测项目");
            }

            bool recognize = (z.Tasks & EZoneTasks.Recognize) != 0;
            if (recognize && !z.Kind.CanRecognize())
            {
                v.Warnings.Add($"区域 {n} 类型为{z.Kind.ToDisplay()}，不支持识别，已忽略识别项目");
            }

            // 只有固定期望值、不识别时，期望值用作字符身份（逐字配对查粘连/断笔/漏印，有字库时逐字比对）。
            bool expectedIsGlyphIdentity = (!string.IsNullOrWhiteSpace(z.Options.GlyphLibraryId) || (z.Kind == EZoneKind.Text && (z.Tasks & EZoneTasks.Grade) != 0))
                && !string.IsNullOrEmpty(z.Content.Expected)
                && string.IsNullOrEmpty(z.Content.Pattern) && z.Content.MinLength == 0 && z.Content.MaxLength == 0 && string.IsNullOrEmpty(z.Content.AllowedChars);
            if (!z.Content.IsEmpty && !recognize && !expectedIsGlyphIdentity)
            {
                v.Errors.Add($"区域 {n} 配置了内容约束但未启用识别");
            }

            if (!string.IsNullOrEmpty(z.Content.Pattern))
            {
                try
                {
                    _ = new Regex(z.Content.Pattern);
                }
                catch (ArgumentException ex)
                {
                    v.Errors.Add($"区域 {n} 正则无效: {ex.Message}");
                }
            }

            if (z.Kind == EZoneKind.Graphic && (z.Tasks & EZoneTasks.Grade) != 0 && string.IsNullOrEmpty(z.Options.ReferenceImage) && z.Options.AnomalyModel == null)
            {
                v.Warnings.Add($"图形区 {n} 未采集参考图，只能评估对比度，无法检测缺墨/多墨");
            }

            if (z.Kind == EZoneKind.Color)
            {
                if (!z.Options.Color.HasReference)
                {
                    v.Warnings.Add($"颜色区 {n} 未采集参考颜色，检测时会报错");
                }

                if (z.Options.Color.MaxDeltaE <= 0)
                {
                    v.Errors.Add($"颜色区 {n} 的允许色差必须大于 0");
                }
            }

            if (!string.IsNullOrWhiteSpace(z.Options.GlyphLibraryId))
            {
                if (z.Kind != EZoneKind.Text && z.Kind != EZoneKind.Auto)
                {
                    v.Warnings.Add($"区域 {n} 不是字符区，单字字库比对不会执行");
                }
                else if ((z.Tasks & EZoneTasks.Grade) == 0)
                {
                    v.Errors.Add($"区域 {n} 绑定了字库但未启用质量检测");
                }
                else if (z.Options.GlyphLibraryRevision <= 0)
                {
                    v.Errors.Add($"区域 {n} 绑定字库 {z.Options.GlyphLibraryId} 时必须指定版本");
                }
                else if ((z.Tasks & EZoneTasks.Recognize) == 0 && string.IsNullOrEmpty(z.Content.Expected))
                {
                    v.Errors.Add($"区域 {n} 单字比对需要识别结果或固定期望值来确定字符身份");
                }
            }

            if (z.Options.AnomalyModel != null)
            {
                if (!z.Options.AnomalyModel.IsValid)
                {
                    v.Errors.Add($"区域 {n} 的良品统计模型无效（至少 {Anomaly.AnomalyTrainer.MinSamples} 张良品）");
                }
                else if ((z.Tasks & EZoneTasks.Grade) == 0)
                {
                    v.Warnings.Add($"区域 {n} 已训练良品统计模型但未启用质量检测，模型不会生效");
                }
            }
        }

        if (recipe.LabelModel != null)
        {
            if (!recipe.LabelModel.IsValid || recipe.LabelModelRect.IsEmpty)
            {
                v.Errors.Add($"整标良品模型无效（至少 {Anomaly.AnomalyTrainer.MinSamples} 张良品，且需有比对区域）");
            }
            else if (recipe.LabelModel.Width != recipe.LabelModelRect.Width || recipe.LabelModel.Height != recipe.LabelModelRect.Height)
            {
                v.Errors.Add($"整标良品模型尺寸 {recipe.LabelModel.Width}x{recipe.LabelModel.Height} 与比对区域 {recipe.LabelModelRect} 不一致");
            }
        }

        RectifySettings rs = recipe.Rectify;
        if (rs.Mode != ERectifyMode.None)
        {
            if (rs.OutputWidth < 0 || rs.OutputHeight < 0 || rs.Margin < 0 || rs.CylinderRadius < 0)
            {
                v.Errors.Add("几何矫正参数不能为负数");
            }

            if (recipe.ImageWidth > 0 && rs.OutputWidth > 0 && (recipe.ImageWidth != rs.OutputWidth || recipe.ImageHeight != rs.OutputHeight))
            {
                v.Errors.Add($"几何矫正输出 {rs.OutputWidth}x{rs.OutputHeight} 与配方图像尺寸 {recipe.ImageWidth}x{recipe.ImageHeight} 不一致（改了矫正参数后需要重新按当前图确定尺寸）");
            }

            if (recipe.ZoningMode != EZoningMode.Auto && (rs.OutputWidth == 0 || rs.OutputHeight == 0))
            {
                v.Warnings.Add("几何矫正未固定输出尺寸：每张图矫正后尺寸可能不同，人工区域会错位");
            }
        }

        if (recipe.ZoningMode == EZoningMode.Auto && recipe.Zones.Any(z => z.Kind != EZoneKind.Ignore))
        {
            v.Warnings.Add("自动分区模式下人工区域只有“忽略区”生效；需要人工区与自动区并存请使用混合模式");
        }

        for (int i = 0; i < recipe.Zones.Count; i++)
        {
            for (int j = i + 1; j < recipe.Zones.Count; j++)
            {
                Zone a = recipe.Zones[i];
                Zone b = recipe.Zones[j];
                // 忽略区不参与；颜色区只是“测量颜色”，可以叠在任何内容上。
                if (a.Kind is EZoneKind.Ignore or EZoneKind.Color || b.Kind is EZoneKind.Ignore or EZoneKind.Color)
                {
                    continue;
                }

                bool blankConflict = (a.Kind == EZoneKind.Blank) != (b.Kind == EZoneKind.Blank);
                if (blankConflict && a.Rect.Intersect(b.Rect).Area > 0)
                {
                    v.Errors.Add($"空白区与其他区域重叠: {a.DisplayName} / {b.DisplayName}（空白区内的内容必然被判为污点）");
                }
            }
        }

        foreach (FieldBinding b in recipe.Bindings)
        {
            if (string.IsNullOrWhiteSpace(b.SourceKey))
            {
                v.Errors.Add($"绑定 {b.DisplayName} 缺少来源字段");
            }

            if (!string.IsNullOrEmpty(b.TargetZoneId) && recipe.Zones.All(z => z.Id != b.TargetZoneId))
            {
                v.Errors.Add($"绑定 {b.DisplayName} 指向不存在的区域 {b.TargetZoneId}");
            }

            if (b.Source == EBindingSource.Zone && recipe.Zones.All(z => z.Id != b.SourceKey))
            {
                v.Errors.Add($"绑定 {b.DisplayName} 的来源区域 {b.SourceKey} 不存在");
            }

            if (b.Source == EBindingSource.Zone && b.TargetZoneId == b.SourceKey)
            {
                v.Errors.Add($"绑定 {b.DisplayName} 不能以自身为来源");
            }

            if (!string.IsNullOrEmpty(b.TargetZoneId))
            {
                Zone? target = recipe.Zones.FirstOrDefault(z => z.Id == b.TargetZoneId);
                if (target != null && (target.Tasks & EZoneTasks.Recognize) == 0)
                {
                    v.Errors.Add($"绑定 {b.DisplayName} 的目标区域 {target.DisplayName} 未启用识别");
                }
            }

            if (string.IsNullOrEmpty(b.TargetZoneId) && b.Source == EBindingSource.Zone)
            {
                v.Errors.Add($"绑定 {b.DisplayName}：区域对区域的交叉校验必须指定目标区域");
            }

            if (!string.IsNullOrEmpty(b.ExtractPattern))
            {
                try
                {
                    _ = new Regex(b.ExtractPattern);
                }
                catch (ArgumentException ex)
                {
                    v.Errors.Add($"绑定 {b.DisplayName} 提取正则无效: {ex.Message}");
                }
            }
        }

        if (recipe.Anchor.Enabled && string.IsNullOrEmpty(recipe.Anchor.Template))
        {
            v.Errors.Add("已启用锚点定位但未采集锚点模板");
        }

        return v;
    }
}
