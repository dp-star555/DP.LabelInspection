namespace DP.LabelInspection.V2.Data;

public enum EBindingSource
{
    /// <summary>上位机/MES 下发的本次任务字段。</summary>
    Job = 0,

    /// <summary>另一个区域的实际读数（交叉校验，例如条码内容 = 人读文字）。</summary>
    Zone = 1,
}
