using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Node;

/// <summary>
/// 标签检测节点的配置包：配方 + 外部资源清单（固定版本 + 摘要）。
/// 配置页编辑的是它的草稿副本；“应用”时校验通过才替换正式配置，“取消”直接丢弃草稿。
/// </summary>
public sealed class LabelNodeConfig
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public InspectionRecipe Recipe { get; set; } = new();

    public List<NodeResource> Resources { get; set; } = new();

    /// <summary>为 true 时，节点必须收到下发数据才运行；缺失按配方策略判定。</summary>
    public bool ExpectJobData { get; set; }

    /// <summary>作者备注。</summary>
    public string? Note { get; set; }

    /// <summary>复核项收集：判“复核”（可选也含 NG）的图像与报告写到现场目录，之后在 Studio 里逐条确认，作为样本库。</summary>
    public ReviewCaptureSettings ReviewCapture { get; set; } = new();

    /// <summary>质量趋势状态目录（基线与最近样本，重启后接着用）；为空时只在内存中保存，重启后重新建立基线。预警参数在配方的 Trend 里。</summary>
    public string? TrendDirectory { get; set; }

    public string Serialize()
    {
        return JsonSerializer.Serialize(this, JsonOptions.Default);
    }

    public static LabelNodeConfig Deserialize(string json)
    {
        LabelNodeConfig config = JsonSerializer.Deserialize<LabelNodeConfig>(json, JsonOptions.Default)
                                 ?? throw new FormatException("节点配置为空");
        if (config.Version > CurrentVersion)
        {
            throw new NotSupportedException($"节点配置版本 v{config.Version} 高于本程序支持的 v{CurrentVersion}");
        }

        config.Recipe ??= new InspectionRecipe();
        config.Resources ??= new List<NodeResource>();
        return config;
    }

    /// <summary>深拷贝（草稿编辑用）。</summary>
    public LabelNodeConfig Clone()
    {
        return Deserialize(Serialize());
    }

    /// <summary>配置摘要：对序列化内容做 SHA-256，用于输出“本次实际使用的配置”与追溯。</summary>
    public string ComputeDigest()
    {
        return Hash(Encoding.UTF8.GetBytes(Serialize()));
    }

    /// <summary>结构校验（不访问文件）：配方有效、字库引用都登记了固定修订与摘要。</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Version != CurrentVersion)
        {
            errors.Add($"配置版本 v{Version} 不受支持");
        }

        errors.AddRange(RecipeValidator.Validate(Recipe).Errors);
        foreach ((string id, int rev) in ReferencedGlyphLibraries(Recipe))
        {
            if (!Resources.Any(r => r.Kind == ENodeResourceKind.GlyphLibrary && r.Location == id && r.Revision == rev))
            {
                errors.Add($"配方引用的字库 {id} r{rev} 未登记为节点资源");
            }
        }

        foreach (NodeResource r in Resources)
        {
            if (string.IsNullOrWhiteSpace(r.Location))
            {
                errors.Add($"资源“{r.Name}”没有位置");
            }

            if (!r.Optional && string.IsNullOrWhiteSpace(r.Sha256))
            {
                errors.Add($"资源“{r.Name}”没有内容摘要");
            }
        }

        if (ReviewCapture.Enabled && string.IsNullOrWhiteSpace(ReviewCapture.Directory))
        {
            errors.Add("已开启复核项收集，但没有指定目录");
        }

        foreach (IGrouping<(ENodeResourceKind, string, int), NodeResource> dup in Resources.GroupBy(r => (r.Kind, r.Location, r.Revision)).Where(g => g.Count() > 1))
        {
            errors.Add($"资源重复：{dup.First()}");
        }

        return errors;
    }

    /// <summary>配方中各区域绑定的字库（ID + 修订）。</summary>
    public static IReadOnlyList<(string Id, int Revision)> ReferencedGlyphLibraries(InspectionRecipe recipe)
    {
        return recipe.Zones
            .Where(z => !string.IsNullOrEmpty(z.Options.GlyphLibraryId))
            .Select(z => (z.Options.GlyphLibraryId!, z.Options.GlyphLibraryRevision))
            .Distinct()
            .ToList();
    }

    internal static string Hash(byte[] data)
    {
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }
}

/// <summary>节点的复核项收集设置。目录是现场路径，不属于配置包的固定资源（不参与摘要核对的文件内容）。</summary>
public sealed class ReviewCaptureSettings
{
    public bool Enabled { get; set; }

    public string Directory { get; set; } = "";

    /// <summary>除了“复核”，判 NG 的也收（便于发现误判）。</summary>
    public bool IncludeFail { get; set; }

    /// <summary>待复核项上限，满了不再收。</summary>
    public int MaxPending { get; set; } = 2000;
}
