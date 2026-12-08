namespace DP.LabelInspection.V2.Data;

/// <summary>比较方式。默认精确比较，不做任何纠错（O/0 不互换）。</summary>
public enum EMatchMode
{
    Exact = 0,
    IgnoreCase = 1,

    /// <summary>忽略所有空白字符。</summary>
    IgnoreWhitespace = 2,

    /// <summary>忽略大小写、空白，并把全角字符折叠为半角。</summary>
    Normalized = 3,

    /// <summary>读数包含期望值即可（用于长文本中嵌入批号等）。</summary>
    Contains = 4,
}
