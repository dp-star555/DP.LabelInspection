using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Zones;

/// <summary>静态内容约束（配方内固定），与下发数据绑定相互独立、同时生效。</summary>
public sealed class ContentRule
{
    /// <summary>固定期望值；为空表示不检查。</summary>
    public string? Expected { get; set; }

    /// <summary>全匹配正则；为空表示不检查。</summary>
    public string? Pattern { get; set; }

    public int MinLength { get; set; }

    /// <summary>0 表示不限。</summary>
    public int MaxLength { get; set; }

    /// <summary>允许字符集合；为空表示不限。</summary>
    public string? AllowedChars { get; set; }

    [JsonIgnore]
    public bool IsEmpty
    {
        get
        {
            return string.IsNullOrEmpty(Expected)
                && string.IsNullOrEmpty(Pattern)
                && MinLength <= 0
                && MaxLength <= 0
                && string.IsNullOrEmpty(AllowedChars);
        }
    }
}
