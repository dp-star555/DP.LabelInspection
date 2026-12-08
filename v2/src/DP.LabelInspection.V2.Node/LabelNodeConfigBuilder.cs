using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Recipes;

namespace DP.LabelInspection.V2.Node;

/// <summary>由配方和本机资源生成节点配置包：自动登记配方引用的字库修订，并对所有文件计算摘要。</summary>
public static class LabelNodeConfigBuilder
{
    public static LabelNodeConfig Build(InspectionRecipe recipe, GlyphLibraryStore? glyphs, string? recModel = null, string? dictionary = null, string? detModel = null, IEnumerable<string>? samples = null)
    {
        var config = new LabelNodeConfig { Recipe = recipe };
        AddFile(config, ENodeResourceKind.OcrRecognizer, "文字识别模型", recModel, false);
        AddFile(config, ENodeResourceKind.OcrDictionary, "识别字典", dictionary, false);
        AddFile(config, ENodeResourceKind.OcrDetector, "文字检测模型", detModel, false);
        RefreshGlyphLibraries(config, glyphs);
        foreach (string s in samples ?? Array.Empty<string>())
        {
            AddFile(config, ENodeResourceKind.SampleImage, "作者样张", s, true);
        }

        return config;
    }

    /// <summary>配方的字库引用变化后，重新登记字库资源（只保留当前引用的修订）。</summary>
    public static void RefreshGlyphLibraries(LabelNodeConfig config, GlyphLibraryStore? glyphs)
    {
        config.Resources.RemoveAll(r => r.Kind == ENodeResourceKind.GlyphLibrary);
        foreach ((string id, int rev) in LabelNodeConfig.ReferencedGlyphLibraries(config.Recipe))
        {
            string? path = glyphs?.PathOf(id, rev);
            config.Resources.Add(new NodeResource
            {
                Kind = ENodeResourceKind.GlyphLibrary,
                Name = glyphs?.Get(id, rev)?.Name ?? id,
                Location = id,
                Revision = rev,
                Sha256 = path != null && File.Exists(path) ? ResourceDigest.OfFile(path) : "",
            });
        }
    }

    public static void AddFile(LabelNodeConfig config, ENodeResourceKind kind, string name, string? path, bool optional)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        config.Resources.RemoveAll(r => r.Kind == kind && r.Kind != ENodeResourceKind.SampleImage);
        config.Resources.Add(new NodeResource
        {
            Kind = kind,
            Name = name,
            Location = path,
            Sha256 = File.Exists(path) ? ResourceDigest.OfFile(path) : "",
            Optional = optional,
        });
    }

    public static IEnumerable<NodeResource> OfKind(this LabelNodeConfig config, ENodeResourceKind kind)
    {
        return config.Resources.Where(r => r.Kind == kind);
    }
}
