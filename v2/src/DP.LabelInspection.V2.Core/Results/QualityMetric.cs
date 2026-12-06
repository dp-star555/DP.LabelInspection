namespace DP.LabelInspection.V2.Results;

/// <summary>单个质量参数。</summary>
public sealed class QualityMetric
{
    public QualityMetric() { }

    public QualityMetric(string key, string name, double value, double grade, string unit = "", bool applicable = true)
    {
        Key = key;
        Name = name;
        Value = value;
        Grade = grade;
        Unit = unit;
        Applicable = applicable;
    }

    /// <summary>稳定键，例如 symbol_contrast。</summary>
    public string Key { get; set; } = "";

    /// <summary>显示名称。</summary>
    public string Name { get; set; } = "";

    public double Value { get; set; }

    public string Unit { get; set; } = "";

    /// <summary>该参数的 0–4 分。</summary>
    public double Grade { get; set; }

    public EGrade Letter
    {
        get { return GradeScale.ToLetter(Grade); }
    }

    /// <summary>false 表示本实现无法测量该参数（不参与综合等级，但在报告中显式列出）。</summary>
    public bool Applicable { get; set; } = true;

    /// <summary>true 表示仅供参考（例如印刷增益），不参与综合等级。</summary>
    public bool Informational { get; set; }

    public string? Note { get; set; }
}
