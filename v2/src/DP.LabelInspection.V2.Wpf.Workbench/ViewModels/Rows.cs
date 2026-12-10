using System;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>结果表的分组（筛选芯片）。</summary>
public enum EResultGroup
{
    Ok,
    Ng,
    Review,
    Imaging,
    Error,

    /// <summary>质量趋势预警（不是本张的判定）。</summary>
    Trend,
}

/// <summary>结果表一行。</summary>
public sealed class ResultRow
{
    public string Category { get; init; } = "";

    public string Name { get; init; } = "";

    public string Kind { get; init; } = "";

    public string Reading { get; init; } = "";

    /// <summary>识别结论（可读/不稳/内容不符/读不出），与“质量”列分开。</summary>
    public string ReadText { get; init; } = "";

    public string Expected { get; init; } = "";

    public string Quality { get; init; } = "";

    public EVerdict Verdict { get; init; }

    public string Message { get; init; } = "";

    public string? ZoneId { get; init; }

    public double ElapsedMs { get; init; }

    /// <summary>成像问题（噪声、反光、对比度）单独归类，提示调光源/相机，而不是印刷 NG。</summary>
    public bool IsImaging { get; init; }

    /// <summary>质量趋势预警行：标签可能仍合格，只提示打印在变差。</summary>
    public bool IsTrend { get; init; }

    public EResultGroup Group
    {
        get
        {
            if (IsTrend)
            {
                return EResultGroup.Trend;
            }

            if (IsImaging)
            {
                return EResultGroup.Imaging;
            }

            return Verdict switch
            {
                EVerdict.Pass => EResultGroup.Ok,
                EVerdict.Review => EResultGroup.Review,
                EVerdict.Fail => EResultGroup.Ng,
                _ => EResultGroup.Error,
            };
        }
    }

    public Tone Tone
    {
        get { return IsTrend ? Tone.Review : IsImaging ? Tone.Imaging : VerdictPresentation.ToTone(Verdict); }
    }

    public string VerdictText
    {
        get { return IsTrend ? "预警" : IsImaging ? "成像" : VerdictPresentation.ToText(Verdict); }
    }

    public string ElapsedText
    {
        get { return ElapsedMs > 0 ? $"{ElapsedMs:F0}" : ""; }
    }
}

/// <summary>数据绑定一行（直接写回配方）。</summary>
public sealed class BindingItem : ObservableObject
{
    public const string AutoTarget = "(自动配对)";

    public BindingItem(FieldBinding model)
    {
        Model = model;
    }

    public FieldBinding Model { get; }

    public string Name
    {
        get { return Model.Name; }
        set
        {
            Model.Name = value;
            Raise();
        }
    }

    /// <summary>空 = 按内容自动配对。</summary>
    public string? TargetZoneId
    {
        get { return Model.TargetZoneId ?? AutoTarget; }
        set
        {
            Model.TargetZoneId = string.IsNullOrEmpty(value) || value == AutoTarget ? null : value;
            Raise();
        }
    }

    public EBindingSource Source
    {
        get { return Model.Source; }
        set
        {
            Model.Source = value;
            Raise();
        }
    }

    public string SourceKey
    {
        get { return Model.SourceKey; }
        set
        {
            Model.SourceKey = value;
            Raise();
        }
    }

    public EMatchMode Match
    {
        get { return Model.Match; }
        set
        {
            Model.Match = value;
            Raise();
        }
    }

    public string? ExtractPattern
    {
        get { return Model.ExtractPattern; }
        set
        {
            Model.ExtractPattern = string.IsNullOrEmpty(value) ? null : value;
            Raise();
        }
    }

    public EZoneKind ExpectedKind
    {
        get { return Model.ExpectedKind; }
        set
        {
            Model.ExpectedKind = value;
            Raise();
        }
    }

    public bool Optional
    {
        get { return Model.Optional; }
        set
        {
            Model.Optional = value;
            Raise();
        }
    }
}

/// <summary>评级阈值表一行：A/B/C/D 边界可编辑（必须单调），方向固定；附当前样张的实测值。</summary>
public sealed class ThresholdRow : ObservableObject
{
    private readonly Func<GradeThresholds> _get;
    private readonly Action<GradeThresholds> _set;
    private readonly Action _edited;
    private string _current = "";
    private string _currentGrade = "";
    private Tone _currentTone;

    public ThresholdRow(string group, string name, string metricKey, EZoneKind[] kinds, Func<GradeThresholds> get, Action<GradeThresholds> set, Action edited)
    {
        Group = group;
        Name = name;
        MetricKey = metricKey;
        Kinds = kinds;
        _get = get;
        _set = set;
        _edited = edited;
    }

    public string Group { get; }

    public string Name { get; }

    /// <summary>对应的 <see cref="QualityMetric.Key"/>。</summary>
    public string MetricKey { get; }

    /// <summary>适用的区域类型（空 = 不限）。</summary>
    public EZoneKind[] Kinds { get; }

    public string Direction
    {
        get { return _get().HigherIsBetter ? "越高越好" : "越低越好"; }
    }

    public GradeThresholds Value
    {
        get { return _get(); }
    }

    public double A
    {
        get { return _get().A; }
        set { Apply(t => t with { A = value }); }
    }

    public double B
    {
        get { return _get().B; }
        set { Apply(t => t with { B = value }); }
    }

    public double C
    {
        get { return _get().C; }
        set { Apply(t => t with { C = value }); }
    }

    public double D
    {
        get { return _get().D; }
        set { Apply(t => t with { D = value }); }
    }

    public string Current
    {
        get { return _current; }
    }

    public string CurrentGrade
    {
        get { return _currentGrade; }
    }

    public Tone CurrentTone
    {
        get { return _currentTone; }
    }

    /// <summary>用当前阈值给实测值定级并显示（null = 无实测）。</summary>
    public void ShowCurrent(double? value)
    {
        if (value is double v)
        {
            var g = (EGrade)(int)Math.Clamp(Math.Round(_get().Discrete(v)), 0, 4);
            _current = v.ToString("0.###");
            _currentGrade = g.ToString();
            _currentTone = VerdictPresentation.GradeTone(g);
        }
        else
        {
            _current = "";
            _currentGrade = "";
            _currentTone = Tone.Neutral;
        }

        RaiseMany(nameof(Current), nameof(CurrentGrade), nameof(CurrentTone));
    }

    private double? _lastValue;

    internal void Remember(double? value)
    {
        _lastValue = value;
        ShowCurrent(value);
    }

    private void Apply(Func<GradeThresholds, GradeThresholds> change)
    {
        GradeThresholds next = change(_get());
        bool monotonic = next.HigherIsBetter
            ? next.A >= next.B && next.B >= next.C && next.C >= next.D
            : next.A <= next.B && next.B <= next.C && next.C <= next.D;
        if (monotonic)
        {
            _set(next);
            _edited();
        }

        RaiseMany(nameof(A), nameof(B), nameof(C), nameof(D));
        ShowCurrent(_lastValue);
    }
}

/// <summary>逐字结果一行。</summary>
public sealed class CharacterRow
{
    public int Number { get; init; }

    public string Char { get; init; } = "";

    public string Grade { get; init; } = "";

    public string Defect { get; init; } = "";

    public string Detail { get; init; } = "";

    /// <summary>多维度等级一览，例如“反差A 墨色B 笔画A 边缘C 完整A 洁净A 形状B 位置A”。</summary>
    public string Dimensions { get; init; } = "";

    /// <summary>识别等级（由置信度换算，与印刷等级分开）。</summary>
    public string ReadGrade { get; init; } = "";

    public Tone Tone { get; init; }
}
