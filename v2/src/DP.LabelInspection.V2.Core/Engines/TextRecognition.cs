using System.Collections.Generic;

namespace DP.LabelInspection.V2.Engines;

/// <summary>单行识别结果。</summary>
public sealed class TextRecognition
{
    public string Text { get; set; } = "";

    /// <summary>行置信度（逐字符概率的几何平均或最小值，由实现说明）。</summary>
    public double Confidence { get; set; }

    public List<double> CharConfidences { get; set; } = new();
}
