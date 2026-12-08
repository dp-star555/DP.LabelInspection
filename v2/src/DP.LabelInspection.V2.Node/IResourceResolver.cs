using System;
using System.IO;
using System.Security.Cryptography;
using DP.LabelInspection.V2.Glyphs;

namespace DP.LabelInspection.V2.Node;

/// <summary>把资源登记解析为本机文件路径。宿主可以替换（例如从流程工程目录或资源服务器取）。</summary>
public interface IResourceResolver
{
    /// <summary>返回本机路径；找不到返回 null。</summary>
    string? Resolve(NodeResource resource);
}

/// <summary>默认解析：文件资源按登记路径，字库按本机字库目录 + 固定修订。</summary>
public sealed class FileResourceResolver : IResourceResolver
{
    private readonly GlyphLibraryStore? _glyphs;

    public FileResourceResolver(GlyphLibraryStore? glyphs)
    {
        _glyphs = glyphs;
    }

    public string? Resolve(NodeResource resource)
    {
        string? path = resource.Kind == ENodeResourceKind.GlyphLibrary
            ? _glyphs?.PathOf(resource.Location, resource.Revision)
            : resource.Location;
        return path != null && File.Exists(path) ? path : null;
    }
}

/// <summary>资源摘要工具。</summary>
public static class ResourceDigest
{
    public static string OfFile(string path)
    {
        using FileStream fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>界面显示用的短摘要，如 sha256:5d2e…9b17。</summary>
    public static string Short(string sha256)
    {
        return string.IsNullOrEmpty(sha256) ? "—" : sha256.Length <= 12 ? "sha256:" + sha256 : $"sha256:{sha256[..4]}…{sha256[^4..]}";
    }
}
