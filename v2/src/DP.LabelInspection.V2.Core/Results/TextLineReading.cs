using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Results;

/// <summary>一行文字的识别结果。</summary>
public sealed class TextLineReading
{
    public string Text { get; set; } = "";

    public double Confidence { get; set; }

    public ImageRect Rect { get; set; }

    public List<double> CharConfidences { get; set; } = new();
}
