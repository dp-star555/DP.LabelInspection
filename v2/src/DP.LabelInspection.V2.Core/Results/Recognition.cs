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

    /// <summary>
    /// 识别余量（0–4）：分别降反差、加模糊、加噪声，各自逐级变差后仍能读出同样内容的级数，取三者最小。
    /// 4 = 三个方向最重一级都可读，0 = 原图能读、某个方向最轻一级就读不出（刚好能读）。null = 未测（策略未开启或本来就读不出）。
    /// </summary>
    public int? Margin { get; set; }

    /// <summary>各方向的余量：contrast（反差）、blur（模糊）、noise（噪声）。</summary>
    public Dictionary<string, int>? MarginLevels { get; set; }

    /// <summary>余量说明：各方向撑过几级、在哪一级读不出、最怕哪个方向。</summary>
    public string? MarginNote { get; set; }

    /// <summary>第二识别方法的结论（例如字库模板逐字分类与识别引擎是否一致），null = 没有第二方法。</summary>
    public string? CrossCheck { get; set; }
}
