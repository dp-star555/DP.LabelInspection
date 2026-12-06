namespace DP.LabelInspection.V2.Imaging;

/// <summary>模板匹配结果：左上角位置与 NCC 得分（-1..1）。</summary>
public readonly record struct MatchResult(int X, int Y, double Score);
