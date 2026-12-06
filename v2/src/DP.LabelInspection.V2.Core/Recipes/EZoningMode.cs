namespace DP.LabelInspection.V2.Recipes;

/// <summary>分区模式。</summary>
public enum EZoningMode
{
    /// <summary>只检测人工划区。</summary>
    Manual = 0,

    /// <summary>不划区：每次运行自动分区。</summary>
    Auto = 1,

    /// <summary>人工划区优先，其余区域自动分区补充（人工区之外的对象也会被检出）。</summary>
    Hybrid = 2,
}
