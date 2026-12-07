using System;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Wpf.Infrastructure;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>评级阈值表的一行（A/B/C/D 边界可编辑，方向固定）。</summary>
public sealed class ThresholdRow : ObservableObject
{
    private readonly Func<GradeThresholds> _get;
    private readonly Action<GradeThresholds> _set;
    private readonly Action _edited;

    public ThresholdRow(string group, string name, Func<GradeThresholds> get, Action<GradeThresholds> set, Action edited)
    {
        Group = group;
        Name = name;
        _get = get;
        _set = set;
        _edited = edited;
    }

    public string Group { get; }

    public string Name { get; }

    public string Direction
    {
        get { return _get().HigherIsBetter ? "越大越好" : "越小越好"; }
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

    /// <summary>边界必须单调（A 最严），否则拒绝修改。</summary>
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

        Raise(nameof(A));
        Raise(nameof(B));
        Raise(nameof(C));
        Raise(nameof(D));
    }
}
