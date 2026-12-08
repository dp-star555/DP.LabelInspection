using System.ComponentModel;
using System.Windows.Media;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>叠加层上的一个只读标记（图像像素坐标）。</summary>
public sealed class OverlayItem
{
    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public string Label { get; init; } = "";

    public Tone Tone { get; init; }

    /// <summary>虚线：自动结果、成像问题等“非人工”标记。</summary>
    public bool Dashed { get; init; }

    /// <summary>半透明填充（缺陷位置）。</summary>
    public bool Filled { get; init; }

    /// <summary>业务方自定义的数据（例如结果行），控件不使用。</summary>
    public object? Tag { get; init; }
}

/// <summary>可在 <see cref="RegionEditor"/> 中编辑的矩形（图像像素坐标）。</summary>
public interface IEditableRegion : INotifyPropertyChanged
{
    double X { get; }

    double Y { get; }

    double Width { get; }

    double Height { get; }

    /// <summary>框上方的名称。</summary>
    string Label { get; }

    /// <summary>框下方的结果文字（可空）。</summary>
    string Caption { get; }

    Tone Tone { get; }

    bool IsSelected { get; set; }

    void SetBounds(int x, int y, int width, int height);
}

/// <summary>指标条的一项。</summary>
public sealed class MetricItem
{
    public string Name { get; init; } = "";

    public string ValueText { get; init; } = "";

    /// <summary>0..1，条长。</summary>
    public double Fraction { get; init; }

    /// <summary>等级字母或“参考”“N/A”。</summary>
    public string Grade { get; init; } = "";

    public Tone Tone { get; init; }

    public string Note { get; init; } = "";
}

/// <summary>耗时条的一段。</summary>
public sealed class TimingSegment
{
    public string Name { get; init; } = "";

    public double Milliseconds { get; init; }
}

/// <summary>瓦片网格的一项（字库字符、缩略图、缺陷切片等）。</summary>
public sealed class TileItem
{
    /// <summary>无图时显示的大字。</summary>
    public string Text { get; init; } = "";

    public ImageSource? Image { get; init; }

    public Tone Tone { get; init; }

    /// <summary>右上角圆点（Neutral 不显示）。</summary>
    public Tone Badge { get; init; }

    public string ToolTip { get; init; } = "";

    public object? Tag { get; init; }
}

/// <summary>样本列表的一项。</summary>
public sealed class SampleItem
{
    public string Name { get; init; } = "";

    public string Note { get; init; } = "";

    public ImageSource? Thumbnail { get; init; }

    public string State { get; init; } = "";

    public Tone Tone { get; init; }

    public object? Tag { get; init; }
}
