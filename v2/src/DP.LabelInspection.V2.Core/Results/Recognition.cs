using System.Collections.Generic;
using DP.LabelInspection.V2.Engines;

namespace DP.LabelInspection.V2.Results;

/// <summary>区域识别结果（字符或码）。</summary>
public sealed class Recognition
{
    /// <summary>读出的完整内容；多行文字以 \n 连接。</summary>
    public string Text { get; set; } = "";

    /// <summary>0–1；码解码成功为 1。</summary>
    public double Confidence { get; set; }

    /// <summary>读取是否可靠（置信度达标、码数量正确）。不可靠的读数不能用于判定“一致”。</summary>
    public bool Reliable { get; set; }

    public EBarcodeSymbology Symbology { get; set; }

    public List<TextLineReading> Lines { get; set; } = new();

    /// <summary>区域内读到的码数量。</summary>
    public int SymbolCount { get; set; }

    public string Engine { get; set; } = "";
}
