namespace DP.LabelInspection.V2.Engines.PaddleOcr;

public sealed class PpOcrRecognizerOptions
{
    /// <summary>模型输入高度（PP-OCRv3/v4/v5 识别模型均为 48）。</summary>
    public int InputHeight { get; set; } = 48;

    /// <summary>最小输入宽度（PaddleOCR 默认 320）。</summary>
    public int MinInputWidth { get; set; } = 320;

    /// <summary>最大输入宽度，超长行会被横向压缩。</summary>
    public int MaxInputWidth { get; set; } = 2400;

    /// <summary>字典末尾是否追加空格字符（PaddleOCR 的 use_space_char，默认 true）；
    /// 实际会按模型输出类别数自动判定，此项仅在两者都可能时作为倾向。</summary>
    public bool UseSpaceChar { get; set; } = true;

    /// <summary>ONNX Runtime 单次推理线程数；0 = 默认。</summary>
    public int IntraOpThreads { get; set; }
}
