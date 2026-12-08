namespace DP.LabelInspection.V2.Glyphs;

/// <summary>单字参考：一个字符在某种字形下的良品灰度图块（不绑定字符串、来源位置）。</summary>
public sealed class GlyphReference
{
    /// <summary>字符（一个 Unicode 文本元素，区分大小写/全半角）。</summary>
    public string Char { get; set; } = "";

    /// <summary>参考图块，格式同 ImageOps.EncodeReference："宽,高,Base64灰度"。</summary>
    public string Image { get; set; } = "";

    /// <summary>采集来源说明（文件名、时间），仅用于追溯。</summary>
    public string? Source { get; set; }
}
