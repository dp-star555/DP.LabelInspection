using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Trends;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>工作台：逐字结果、质量趋势预警、一维码标准宽高比。</summary>
public sealed partial class EditorSession
{
    private QualityTrendMonitor? _trend;
    private bool _showChars = true;

    public ICommand ResetTrendCommand { get; private set; } = null!;

    public ICommand UseAspectAsReferenceCommand { get; private set; } = null!;

    /// <summary>逐字标注图层（低于 B 的字标出等级和缺陷类型）。</summary>
    public BulkObservableCollection<OverlayItem> CharOverlays { get; } = new();

    /// <summary>当前区域的逐字结果。</summary>
    public BulkObservableCollection<CharacterRow> SelectedCharacters { get; } = new();

    public bool ShowChars
    {
        get { return _showChars; }
        set { Set(ref _showChars, value); }
    }

    /// <summary>质量趋势（工作台检测和批量检测都会记录；产线上由节点记录）。</summary>
    public QualityTrendMonitor Trend
    {
        get { return _trend ??= new QualityTrendMonitor(_host.TrendDirectory); }
    }

    public bool TrendEnabled
    {
        get { return _recipe.Trend.Enabled; }
        set => EditRecipe(() => _recipe.Trend.Enabled = value);
    }

    public int TrendBaselineCount
    {
        get { return _recipe.Trend.BaselineCount; }
        set => EditRecipe(() => _recipe.Trend.BaselineCount = Math.Clamp(value, 5, 1000));
    }

    public int TrendWindow
    {
        get { return _recipe.Trend.Window; }
        set => EditRecipe(() => _recipe.Trend.Window = Math.Clamp(value, 3, 500));
    }

    public double TrendDropGrades
    {
        get { return _recipe.Trend.DropGrades; }
        set => EditRecipe(() => _recipe.Trend.DropGrades = Math.Clamp(value, 0.1, 4));
    }

    public string TrendStatus
    {
        get { return Trend.Summary(_recipe).ToString(); }
    }

    private void InitializeQuality()
    {
        ResetTrendCommand = new RelayCommand(ResetTrend);
        UseAspectAsReferenceCommand = new RelayCommand(UseAspectAsReference, () => !IsBusy && SelectedZone is { IsCode: true } && MeasuredAspect(SelectedZone.Id) != null);
        RecipeReplaced += (_, _) => RaiseMany(nameof(TrendEnabled), nameof(TrendBaselineCount), nameof(TrendWindow), nameof(TrendDropGrades), nameof(TrendStatus));
    }

    private void ObserveTrend(InspectionReport report, InspectionRecipe snapshot)
    {
        try
        {
            Trend.Observe(report, snapshot);
        }
        catch (Exception ex)
        {
            // 趋势只是提醒，失败不影响检测。
            Warnings.Add("质量趋势记录失败：" + ex.Message);
        }

        RaiseTrendStatus();
    }

    private void RaiseTrendStatus()
    {
        Raise(nameof(TrendStatus));
    }

    private void ResetTrend()
    {
        if (!Dialogs.Confirm($"重新建立配方“{_recipe.Name}”的质量趋势基线？\n换打印机、色带型号或改了配方后使用。", "重置趋势基线"))
        {
            return;
        }

        Trend.Reset(_recipe.Name);
        RaiseTrendStatus();
        Status = "已重置趋势基线，接下来的标签将重新建立基线";
    }

    /// <summary>最近一次检测中该区域的一维码宽高比。</summary>
    private double? MeasuredAspect(string zoneId)
    {
        return _report?.Zones.FirstOrDefault(z => z.ZoneId == zoneId)?.Quality?.Metrics.FirstOrDefault(m => m.Key == "symbol_aspect")?.Value;
    }

    private void UseAspectAsReference()
    {
        if (SelectedZone == null || MeasuredAspect(SelectedZone.Id) is not double aspect)
        {
            return;
        }

        SelectedZone.ReferenceAspectText = aspect.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        Status = $"已把当前条码的宽高比 {aspect:F4} 设为标准值（请确认当前图是良品）";
    }

    private static IEnumerable<OverlayItem> CharacterMarkers(InspectionReport report)
    {
        foreach (ZoneResult z in report.Zones)
        {
            foreach (CharacterResult c in z.Characters)
            {
                bool bad = c.Grade < 2.5;
                yield return new OverlayItem
                {
                    X = c.Rect.X - 1,
                    Y = c.Rect.Y - 1,
                    Width = c.Rect.Width + 2,
                    Height = c.Rect.Height + 2,
                    Tone = VerdictPresentation.GradeTone(c.Letter),
                    Dashed = !bad,
                    Filled = c.Defect is ECharDefect.Missing or ECharDefect.Touching or ECharDefect.Broken,
                    Label = bad ? $"{c.Char} {c.Letter} {CharacterResult.DefectText(c.Defect)}".Trim() : "",
                };
            }
        }
    }

    private void ShowCharactersFor(ZoneResult? zr)
    {
        if (zr == null || zr.Characters.Count == 0)
        {
            SelectedCharacters.ReplaceAll(Array.Empty<CharacterRow>());
            return;
        }

        SelectedCharacters.ReplaceAll(zr.Characters.Select(c => new CharacterRow
        {
            Number = c.Index + 1,
            Char = c.Char ?? "?",
            Grade = c.Letter.ToString(),
            Defect = CharacterResult.DefectText(c.Defect),
            Detail = c.Detail ?? "",
            Dimensions = string.Join(" ", c.Dimensions.Where(d => d.Key != Quality.CharacterDimensions.Readability).Select(d => $"{Short(d.Name)}{GradeScale.ToLetter(d.Grade)}")),
            ReadGrade = c.ReadGrade is double rg ? GradeScale.ToLetter(rg).ToString() : "",
            Tone = VerdictPresentation.GradeTone(c.Letter),
        }));
    }

    private static string Short(string name)
    {
        return name.Length <= 2 ? name : name[..2];
    }
}
