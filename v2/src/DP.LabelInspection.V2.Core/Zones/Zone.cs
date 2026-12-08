using System;
using DP.LabelInspection.V2.Imaging;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Zones;

/// <summary>一个检测区域：位置 + 类型 + 检测项目 + 约束与参数。</summary>
public sealed class Zone
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);

    public string Name { get; set; } = "";

    public ImageRect Rect { get; set; }

    public EZoneKind Kind { get; set; } = EZoneKind.Auto;

    public EZoneTasks Tasks { get; set; } = EZoneTasks.All;

    public EZoneOrigin Origin { get; set; } = EZoneOrigin.Manual;

    public ContentRule Content { get; set; } = new();

    public ZoneOptions Options { get; set; } = new();

    [JsonIgnore]
    public string DisplayName
    {
        get { return string.IsNullOrWhiteSpace(Name) ? Id : Name; }
    }

    public Zone Clone()
    {
        return new Zone
        {
            Id = Id,
            Name = Name,
            Rect = Rect,
            Kind = Kind,
            Tasks = Tasks,
            Origin = Origin,
            Content = new ContentRule
            {
                Expected = Content.Expected,
                Pattern = Content.Pattern,
                MinLength = Content.MinLength,
                MaxLength = Content.MaxLength,
                AllowedChars = Content.AllowedChars,
            },
            Options = Options.Clone(),
        };
    }
}
