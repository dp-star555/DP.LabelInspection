namespace DP.LabelInspection.V2.Results;

/// <summary>判定。数值越大越严重，整体判定取最严重值。</summary>
public enum EVerdict
{
    Pass = 0,

    /// <summary>不确定（读取不可靠、数据缺失、覆盖不足），需要人工复核，不等于合格。</summary>
    Review = 1,

    Fail = 2,

    /// <summary>执行异常（引擎缺失、算法异常、超时）。产线输出按 NG 处理，但与印刷缺陷区分。</summary>
    Error = 3,
}
