namespace DP.LabelInspection.V2.Glyphs;

/// <summary>按 ID + 修订号取字库。实现必须线程安全；找不到返回 null。</summary>
public interface IGlyphLibraryProvider
{
    GlyphLibrary? Get(string id, int revision);
}
