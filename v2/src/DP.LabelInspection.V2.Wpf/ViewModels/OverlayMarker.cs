using System.Windows.Media;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>画布上的结果标记（自动区域、缺陷位置、杂墨等）。</summary>
public sealed class OverlayMarker
{
    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public Brush Stroke { get; init; } = Brushes.Red;

    public string Label { get; init; } = "";

    public bool Dashed { get; init; }

    public DoubleCollection? DashArray
    {
        get { return Dashed ? new DoubleCollection { 4, 3 } : null; }
    }
}
