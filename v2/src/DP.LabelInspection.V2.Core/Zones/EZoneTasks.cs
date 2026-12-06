using System;

namespace DP.LabelInspection.V2.Zones;

/// <summary>区域检测项目：识别（读出内容）与质量（打印评分）相互独立，可单选或同时启用。</summary>
[Flags]
public enum EZoneTasks
{
    None = 0,
    Recognize = 1,
    Grade = 2,
    All = Recognize | Grade,
}
