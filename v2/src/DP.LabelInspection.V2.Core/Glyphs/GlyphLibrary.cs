using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>
/// 单字字库的一个不可变修订。配方区域绑定“字库 ID + 修订号”，字库更新只产生新修订，
/// 不会悄悄改变已有配方的检测依据。
/// </summary>
public sealed class GlyphLibrary
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public int Revision { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public List<GlyphReference> Glyphs { get; set; } = new();

    public GlyphReference? Find(string ch)
    {
        return Glyphs.FirstOrDefault(g => string.Equals(g.Char, ch, StringComparison.Ordinal));
    }
}
