namespace DP.LabelInspection.V2.Results;

/// <summary>识别结论（与印刷质量无关）。</summary>
public enum EReadStatus
{
    /// <summary>本区域不做识别（图形、空白、颜色区，或只评级的文字区）。</summary>
    NotApplicable = 0,

    /// <summary>读出且可靠，内容约束（如有）满足。</summary>
    Read,

    /// <summary>读出了，但不可靠（置信度低、码数量不对、识别余量小、多引擎不一致）。</summary>
    Uncertain,

    /// <summary>读出了，但内容与期望/格式/下发数据不符。</summary>
    Mismatch,

    /// <summary>读不出。</summary>
    Unreadable,
}

public static class ReadStatusText
{
    public static string ToDisplay(this EReadStatus s)
    {
        return s switch
        {
            EReadStatus.Read => "可读",
            EReadStatus.Uncertain => "可读·不稳",
            EReadStatus.Mismatch => "内容不符",
            EReadStatus.Unreadable => "读不出",
            _ => "—",
        };
    }
}
