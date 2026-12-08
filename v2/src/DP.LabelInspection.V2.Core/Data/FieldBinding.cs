using DP.LabelInspection.V2.Zones;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Data;

/// <summary>
/// 数据绑定：把区域读数与下发字段（或另一个区域的读数）关联校验。
/// TargetZoneId 为空时为“自动绑定”：运行时按内容相似度在候选区域中寻找最匹配的一个——
/// 这是不划区（自动分区）时让下发数据仍可校验的关键。
/// </summary>
public sealed class FieldBinding
{
    public string Name { get; set; } = "";

    /// <summary>被校验的区域；为空表示按内容自动配对。</summary>
    public string? TargetZoneId { get; set; }

    public EBindingSource Source { get; set; } = EBindingSource.Job;

    /// <summary>下发字段名或来源区域 ID。</summary>
    public string SourceKey { get; set; } = "";

    public EMatchMode Match { get; set; } = EMatchMode.Exact;

    /// <summary>
    /// 可选：对目标区域读数先用正则提取（取第一个捕获组，无捕获组取整体匹配）再比较。
    /// 例如条码内容 "(01)06912345678901(10)LOT123" 用 "\(10\)(\w+)" 提取批号。
    /// </summary>
    public string? ExtractPattern { get; set; }

    /// <summary>自动配对时限制候选区域类型；Auto 表示不限（字符、码都参与）。</summary>
    public EZoneKind ExpectedKind { get; set; } = EZoneKind.Auto;

    /// <summary>字段缺失或空值时是否允许跳过。</summary>
    public bool Optional { get; set; }

    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name))
            {
                return Name;
            }

            return (Source == EBindingSource.Job ? "job:" : "zone:") + SourceKey;
        }
    }
}
