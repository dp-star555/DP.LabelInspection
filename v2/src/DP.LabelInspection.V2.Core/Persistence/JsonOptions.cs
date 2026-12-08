using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Persistence;

/// <summary>V2 统一的 JSON 选项（配方、报告、字库、节点配置包共用）。</summary>
public static class JsonOptions
{
    /// <summary>缩进、camelCase、枚举按名称。</summary>
    public static readonly JsonSerializerOptions Default = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
