using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Engines;

/// <summary>文字检测得到的一个文本行框。</summary>
public readonly record struct DetectedText(ImageRect Rect, double Score);
