namespace DP.LabelInspection.V2.Zones;

public enum EZoneOrigin
{
    /// <summary>人工划区，几何与参数固定。</summary>
    Manual = 0,

    /// <summary>运行时自动分区得到，只存在于本次报告中。</summary>
    Auto = 1,
}
