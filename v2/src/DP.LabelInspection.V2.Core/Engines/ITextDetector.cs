using System.Collections.Generic;
using System.Threading;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Engines;

/// <summary>文字行检测（例如飞桨 PP-OCR det/DB）。可选：缺失时自动分区退化为形态学文本行检测。</summary>
public interface ITextDetector
{
    string Name { get; }

    IReadOnlyList<DetectedText> Detect(GrayImage image, CancellationToken cancellationToken);
}
