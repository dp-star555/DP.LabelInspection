using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>判定徽章：大字结论 + 一行说明，颜色由色调决定。</summary>
public class VerdictBadge : Control
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(Tone), typeof(VerdictBadge), new PropertyMetadata(Tone.Neutral));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(VerdictBadge), new PropertyMetadata("—"));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(string), typeof(VerdictBadge), new PropertyMetadata(""));

    static VerdictBadge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(VerdictBadge), new FrameworkPropertyMetadata(typeof(VerdictBadge)));
    }

    public Tone Tone
    {
        get { return (Tone)GetValue(ToneProperty); }
        set { SetValue(ToneProperty, value); }
    }

    public string Text
    {
        get { return (string)GetValue(TextProperty); }
        set { SetValue(TextProperty, value); }
    }

    public string Detail
    {
        get { return (string)GetValue(DetailProperty); }
        set { SetValue(DetailProperty, value); }
    }
}

/// <summary>带色调的小标签。</summary>
public class Pill : ContentControl
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(Tone), typeof(Pill), new PropertyMetadata(Tone.Neutral));

    static Pill()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Pill), new FrameworkPropertyMetadata(typeof(Pill)));
    }

    public Tone Tone
    {
        get { return (Tone)GetValue(ToneProperty); }
        set { SetValue(ToneProperty, value); }
    }
}

/// <summary>指标条：名称、数值、横条（按 Fraction）与等级。ItemsSource 为 <see cref="MetricItem"/>。</summary>
public class MetricBars : ItemsControl
{
    static MetricBars()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(MetricBars), new FrameworkPropertyMetadata(typeof(MetricBars)));
    }
}

/// <summary>分段选择（单选）。ItemsSource 可以是字符串或带 DisplayMemberPath 的对象。</summary>
public class SegmentedControl : ListBox
{
    static SegmentedControl()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SegmentedControl), new FrameworkPropertyMetadata(typeof(SegmentedControl)));
    }
}

/// <summary>瓦片网格（字库字符、良品缩略图、缺陷切片）。ItemsSource 为 <see cref="TileItem"/>。</summary>
public class TileGrid : ListBox
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(TileGrid), new PropertyMetadata(6));

    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(nameof(TileHeight), typeof(double), typeof(TileGrid), new PropertyMetadata(44.0));

    static TileGrid()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(TileGrid), new FrameworkPropertyMetadata(typeof(TileGrid)));
    }

    public int Columns
    {
        get { return (int)GetValue(ColumnsProperty); }
        set { SetValue(ColumnsProperty, value); }
    }

    public double TileHeight
    {
        get { return (double)GetValue(TileHeightProperty); }
        set { SetValue(TileHeightProperty, value); }
    }
}

/// <summary>样本列表：缩略图 + 名称 + 说明 + 状态标签。ItemsSource 为 <see cref="SampleItem"/>。</summary>
public class SampleSetList : ListBox
{
    static SampleSetList()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SampleSetList), new FrameworkPropertyMetadata(typeof(SampleSetList)));
    }
}

/// <summary>结果表：开启行列虚拟化、只读、整行选择的 DataGrid。列由使用方定义。</summary>
public class ResultGrid : DataGrid
{
    public ResultGrid()
    {
        AutoGenerateColumns = false;
        IsReadOnly = true;
        SelectionMode = DataGridSelectionMode.Single;
        SelectionUnit = DataGridSelectionUnit.FullRow;
        HeadersVisibility = DataGridHeadersVisibility.Column;
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        CanUserAddRows = false;
        CanUserDeleteRows = false;
        EnableRowVirtualization = true;
        EnableColumnVirtualization = true;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        RowHeight = 28;
    }
}

/// <summary>阶段耗时条：按耗时比例画堆叠条，下方图例。</summary>
[TemplatePart(Name = "PART_Bar", Type = typeof(Grid))]
[TemplatePart(Name = "PART_Legend", Type = typeof(ItemsControl))]
public class TimingBar : Control
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IEnumerable), typeof(TimingBar), new PropertyMetadata(null, (d, _) => ((TimingBar)d).Rebuild()));

    public static readonly DependencyProperty TotalTextProperty = DependencyProperty.Register(nameof(TotalText), typeof(string), typeof(TimingBar), new PropertyMetadata(""));

    private static readonly Brush[] Palette = MakePalette("#1D4ED8", "#0E7490", "#7C3AED", "#B45309", "#15803D", "#BE185D", "#57606A", "#0369A1");
    private Grid? _bar;
    private ItemsControl? _legend;

    static TimingBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(TimingBar), new FrameworkPropertyMetadata(typeof(TimingBar)));
    }

    public IEnumerable? Segments
    {
        get { return (IEnumerable?)GetValue(SegmentsProperty); }
        set { SetValue(SegmentsProperty, value); }
    }

    public string TotalText
    {
        get { return (string)GetValue(TotalTextProperty); }
        set { SetValue(TotalTextProperty, value); }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _bar = GetTemplateChild("PART_Bar") as Grid;
        _legend = GetTemplateChild("PART_Legend") as ItemsControl;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_bar == null || _legend == null)
        {
            return;
        }

        _bar.Children.Clear();
        _bar.ColumnDefinitions.Clear();
        List<TimingSegment> segs = Segments?.OfType<TimingSegment>().Where(s => s.Milliseconds > 0).ToList() ?? new List<TimingSegment>();
        var legend = new List<object>();
        for (int i = 0; i < segs.Count; i++)
        {
            Brush b = Palette[i % Palette.Length];
            _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(segs[i].Milliseconds, GridUnitType.Star) });
            var cell = new Border { Background = b, Margin = new Thickness(0, 0, i < segs.Count - 1 ? 1 : 0, 0), ToolTip = $"{segs[i].Name} {segs[i].Milliseconds:F0} ms" };
            Grid.SetColumn(cell, i);
            _bar.Children.Add(cell);
            legend.Add(new { Brush = b, Text = $"{segs[i].Name} {segs[i].Milliseconds:F0}" });
        }

        _legend.ItemsSource = legend;
    }

    private static Brush[] MakePalette(params string[] colors)
    {
        return colors.Select(c =>
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
            b.Freeze();
            return (Brush)b;
        }).ToArray();
    }
}

/// <summary>比例 × 可用宽度（指标条长度）。</summary>
public sealed class FractionWidthConverter : System.Windows.Data.IMultiValueConverter
{
    public static FractionWidthConverter Instance { get; } = new();

    public object Convert(object[] values, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        double f = values.Length > 0 && values[0] is double a ? a : 0;
        double w = values.Length > 1 && values[1] is double b ? b : 0;
        return System.Math.Max(0, System.Math.Min(1, f)) * w;
    }

    public object[] ConvertBack(object value, System.Type[] targetTypes, object? parameter, System.Globalization.CultureInfo culture)
    {
        throw new System.NotSupportedException();
    }
}
