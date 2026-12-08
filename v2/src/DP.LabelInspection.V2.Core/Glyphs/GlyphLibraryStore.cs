using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DP.LabelInspection.V2.Persistence;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>
/// 文件型字库仓库：每个修订一个文件 <c>{id}.r{revision}.json</c>，写入后不再覆盖（已存在即拒绝）。
/// 读取结果按 (id, revision) 缓存。
/// </summary>
public sealed class GlyphLibraryStore : IGlyphLibraryProvider
{
    private readonly ConcurrentDictionary<(string, int), GlyphLibrary> _cache = new();

    public GlyphLibraryStore(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public string Directory { get; }

    public GlyphLibrary? Get(string id, int revision)
    {
        if (_cache.TryGetValue((id, revision), out GlyphLibrary? lib))
        {
            return lib;
        }

        string path = PathOf(id, revision);
        if (!File.Exists(path))
        {
            return null;
        }

        lib = JsonSerializer.Deserialize<GlyphLibrary>(File.ReadAllText(path), JsonOptions.Default);
        if (lib == null || lib.Id != id || lib.Revision != revision)
        {
            throw new InvalidDataException($"字库文件内容与文件名不一致: {path}");
        }

        _cache[(id, revision)] = lib;
        return lib;
    }

    public int LatestRevision(string id)
    {
        return Revisions(id).DefaultIfEmpty(0).Max();
    }

    public IEnumerable<int> Revisions(string id)
    {
        string prefix = id + ".r";
        foreach (string f in System.IO.Directory.EnumerateFiles(Directory, id + ".r*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(f);
            if (name.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(prefix.Length), out int rev))
            {
                yield return rev;
            }
        }
    }

    public IReadOnlyList<(string Id, string Name, int Revision)> List()
    {
        var result = new List<(string, string, int)>();
        foreach (string id in System.IO.Directory.EnumerateFiles(Directory, "*.r*.json")
                     .Select(f => Path.GetFileNameWithoutExtension(f))
                     .Select(n => n.Substring(0, n.LastIndexOf(".r", StringComparison.Ordinal)))
                     .Distinct())
        {
            int rev = LatestRevision(id);
            GlyphLibrary? lib = Get(id, rev);
            result.Add((id, lib?.Name ?? id, rev));
        }

        return result;
    }

    /// <summary>
    /// 在 baseRevision 基础上发布新修订（合并新字形：同字符替换，其余保留）。
    /// baseRevision 不是当前最新修订时拒绝（防止并发编辑丢失）。返回新修订。
    /// </summary>
    public GlyphLibrary Publish(string id, string name, int baseRevision, IEnumerable<GlyphReference> glyphs, IEnumerable<string>? remove = null)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".r", StringComparison.Ordinal))
        {
            throw new ArgumentException($"字库 ID 无效: {id}", nameof(id));
        }

        int latest = LatestRevision(id);
        if (baseRevision != latest)
        {
            throw new InvalidOperationException($"字库 {id} 已有新修订 r{latest}，请基于最新修订编辑（当前基于 r{baseRevision}）");
        }

        var merged = new Dictionary<string, GlyphReference>(StringComparer.Ordinal);
        GlyphLibrary? baseLib = latest > 0 ? Get(id, latest) : null;
        if (baseLib != null)
        {
            foreach (GlyphReference g in baseLib.Glyphs)
            {
                merged[g.Char] = g;
            }
        }

        foreach (GlyphReference g in glyphs)
        {
            merged[g.Char] = g;
        }

        foreach (string r in remove ?? Array.Empty<string>())
        {
            merged.Remove(r);
        }

        var lib = new GlyphLibrary
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? baseLib?.Name ?? id : name,
            Revision = latest + 1,
            Glyphs = merged.Values.OrderBy(g => g.Char, StringComparer.Ordinal).ToList(),
        };
        string path = PathOf(id, lib.Revision);
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
        {
            w.Write(JsonSerializer.Serialize(lib, JsonOptions.Default));
        }

        _cache[(id, lib.Revision)] = lib;
        return lib;
    }

    /// <summary>某一修订的文件路径（文件可能不存在）。节点配置包按该文件计算内容摘要。</summary>
    public string PathOf(string id, int revision)
    {
        return Path.Combine(Directory, $"{id}.r{revision}.json");
    }
}
