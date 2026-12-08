using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>采集到的字符与字库现有参考相比的状态。</summary>
public enum EGlyphCandidateState
{
    /// <summary>字库里没有这个字符。</summary>
    New,

    /// <summary>与参考基本一致（差异不超过“相同”阈值）。</summary>
    Same,

    /// <summary>与参考差异明显（可能换了字体/打印头），需要人确认是否替换。</summary>
    Changed,
}

/// <summary>对某个字符的处理决定。</summary>
public enum EGlyphDecision
{
    /// <summary>保留字库原样（新字符则不加入）。</summary>
    Keep,

    /// <summary>新增或用本次采集替换参考。</summary>
    Accept,

    /// <summary>从字库删除该字符。</summary>
    Remove,
}

/// <summary>一张良品样张在某个文字区域上的切分结果。</summary>
public sealed class GlyphSample
{
    public string Name { get; init; } = "";

    public ImageRect ZoneRect { get; init; }

    public IReadOnlyList<ImageRect> Lines { get; init; } = Array.Empty<ImageRect>();

    public IReadOnlyList<(ImageRect Rect, GrayImage Patch)> Segments { get; init; } = Array.Empty<(ImageRect, GrayImage)>();

    /// <summary>按顺序的字符身份（不含空白）。</summary>
    public IReadOnlyList<string> Identities { get; init; } = Array.Empty<string>();

    /// <summary>字符块数与字符数一致时才能一一配对。</summary>
    public bool IsMatched
    {
        get { return Segments.Count == Identities.Count && Segments.Count > 0; }
    }

    public string Message
    {
        get
        {
            if (Segments.Count == 0)
            {
                return "区域内没有切出字符块";
            }

            if (Identities.Count == 0)
            {
                return "没有字符身份（请先识别、填写固定期望值或手动输入）";
            }

            return IsMatched
                ? $"{Segments.Count} 个字符块与 {Identities.Count} 个字符一一对应"
                : $"切出 {Segments.Count} 个字符块，但文字有 {Identities.Count} 个字符（粘连、断字或多印/漏印）：请修改文字或调整区域";
        }
    }

    /// <summary>按与检测相同的切行、切字方式分析一张样张。</summary>
    public static GlyphSample Analyze(GrayImage image, ImageRect zoneRect, bool multiLine, string? text, string name)
    {
        ImageRect rect = zoneRect.ClampTo(image.Width, image.Height);
        List<ImageRect> lines = rect.IsEmpty ? new List<ImageRect>() : TextLineSplitter.Split(image, rect, multiLine);
        var segs = new List<(ImageRect, GrayImage)>();
        foreach (ImageRect l in lines)
        {
            segs.AddRange(GlyphSegmenter.Segment(image, l));
        }

        return new GlyphSample
        {
            Name = name,
            ZoneRect = rect,
            Lines = lines,
            Segments = segs,
            Identities = GlyphSegmenter.TextElements((text ?? "").Replace("\r", "").Replace("\n", "")),
        };
    }
}

/// <summary>一个字符的候选参考（来自本次采集）。</summary>
public sealed class GlyphCandidate
{
    public string Char { get; init; } = "";

    /// <summary>第一张样张里该字符的图块（作为参考候选）。</summary>
    public GrayImage Patch { get; init; } = new(1, 1);

    public string Source { get; init; } = "";

    public EGlyphCandidateState State { get; internal set; }

    /// <summary>与字库现有参考的差异比（新字符为 0）。</summary>
    public double DifferenceFromReference { get; internal set; }

    /// <summary>出现次数（所有样张合计）。</summary>
    public int Occurrences { get; internal set; }

    /// <summary>各次出现与候选之间的最大差异，越小说明良品之间越一致。</summary>
    public double WorstSpread { get; internal set; }
}

/// <summary>
/// 字库编辑草稿：基于某一修订，加入若干良品样张的采集结果，逐字决定新增/替换/保留/删除，最后发布为新修订。
/// 纯算法，不依赖界面，便于测试。
/// </summary>
public sealed class GlyphDraft
{
    private readonly Dictionary<string, GlyphCandidate> _candidates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EGlyphDecision> _decisions = new(StringComparer.Ordinal);
    private readonly List<GlyphSample> _samples = new();

    /// <param name="baseLibrary">编辑的基础修订；新建字库为 null。</param>
    /// <param name="sameThreshold">差异比不超过该值视为“一致”（建议取评级 A 档上限）。</param>
    public GlyphDraft(GlyphLibrary? baseLibrary, double sameThreshold = 0.03)
    {
        Base = baseLibrary;
        SameThreshold = sameThreshold;
    }

    public GlyphLibrary? Base { get; }

    public int BaseRevision
    {
        get { return Base?.Revision ?? 0; }
    }

    public double SameThreshold { get; }

    public IReadOnlyList<GlyphSample> Samples
    {
        get { return _samples; }
    }

    public IReadOnlyDictionary<string, GlyphCandidate> Candidates
    {
        get { return _candidates; }
    }

    /// <summary>字库现有字符与候选字符的并集（排序）。</summary>
    public IReadOnlyList<string> Characters
    {
        get
        {
            return (Base?.Glyphs.Select(g => g.Char) ?? Enumerable.Empty<string>())
                .Concat(_candidates.Keys)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>加入一张已配对的样张；未配对（块数≠字数）的样张拒绝加入。</summary>
    public void AddSample(GlyphSample sample)
    {
        if (!sample.IsMatched)
        {
            throw new InvalidOperationException(sample.Message);
        }

        _samples.Add(sample);
        for (int i = 0; i < sample.Identities.Count; i++)
        {
            string ch = sample.Identities[i];
            GrayImage patch = sample.Segments[i].Patch;
            if (!_candidates.TryGetValue(ch, out GlyphCandidate? c))
            {
                c = new GlyphCandidate { Char = ch, Patch = patch, Source = sample.Name };
                GlyphReference? reference = Base?.Find(ch);
                if (reference == null)
                {
                    c.State = EGlyphCandidateState.New;
                }
                else
                {
                    c.DifferenceFromReference = GlyphComparer.Difference(patch, ImageOps.DecodeReference(reference.Image), out _);
                    c.State = c.DifferenceFromReference <= SameThreshold ? EGlyphCandidateState.Same : EGlyphCandidateState.Changed;
                }

                _candidates[ch] = c;
            }
            else
            {
                c.WorstSpread = Math.Max(c.WorstSpread, GlyphComparer.Difference(patch, c.Patch, out _));
            }

            c.Occurrences++;
        }
    }

    /// <summary>当前决定。默认：新字符加入，已有字符保留（替换需要人确认）。</summary>
    public EGlyphDecision DecisionFor(string ch)
    {
        if (_decisions.TryGetValue(ch, out EGlyphDecision d))
        {
            return d;
        }

        return _candidates.TryGetValue(ch, out GlyphCandidate? c) && c.State == EGlyphCandidateState.New ? EGlyphDecision.Accept : EGlyphDecision.Keep;
    }

    public void SetDecision(string ch, EGlyphDecision decision)
    {
        if (decision == EGlyphDecision.Accept && !_candidates.ContainsKey(ch))
        {
            throw new InvalidOperationException($"字符“{ch}”没有采集到候选，不能加入/替换");
        }

        _decisions[ch] = decision;
    }

    /// <summary>草稿生效后的参考（发布后会是什么样）；没有返回 null。</summary>
    public GrayImage? EffectiveReference(string ch)
    {
        EGlyphDecision d = DecisionFor(ch);
        if (d == EGlyphDecision.Remove)
        {
            return null;
        }

        if (d == EGlyphDecision.Accept && _candidates.TryGetValue(ch, out GlyphCandidate? c))
        {
            return c.Patch;
        }

        GlyphReference? r = Base?.Find(ch);
        return r == null ? null : ImageOps.DecodeReference(r.Image);
    }

    public (int Added, int Replaced, int Removed) PendingChanges()
    {
        int added = 0;
        int replaced = 0;
        int removed = 0;
        foreach (string ch in Characters)
        {
            EGlyphDecision d = DecisionFor(ch);
            bool inBase = Base?.Find(ch) != null;
            if (d == EGlyphDecision.Accept)
            {
                if (inBase)
                {
                    replaced++;
                }
                else
                {
                    added++;
                }
            }
            else if (d == EGlyphDecision.Remove && inBase)
            {
                removed++;
            }
        }

        return (added, replaced, removed);
    }

    /// <summary>发布内容：要写入的字形与要删除的字符。</summary>
    public (List<GlyphReference> Glyphs, List<string> Remove) BuildPublish()
    {
        var glyphs = new List<GlyphReference>();
        var remove = new List<string>();
        foreach (string ch in Characters)
        {
            EGlyphDecision d = DecisionFor(ch);
            if (d == EGlyphDecision.Accept)
            {
                GlyphCandidate c = _candidates[ch];
                glyphs.Add(new GlyphReference { Char = ch, Image = ImageOps.EncodeReference(c.Patch), Source = c.Source });
            }
            else if (d == EGlyphDecision.Remove && Base?.Find(ch) != null)
            {
                remove.Add(ch);
            }
        }

        return (glyphs, remove);
    }

    /// <summary>
    /// 用草稿比对一张图（试比对）：返回每个字符的差异比与位置；字库缺字时差异为 NaN。块数≠字数时返回空并给出原因。
    /// </summary>
    public IReadOnlyList<(string Char, double Difference, ImageRect Rect)> Compare(GlyphSample sample, out string message)
    {
        var list = new List<(string, double, ImageRect)>();
        if (!sample.IsMatched)
        {
            message = sample.Message;
            return list;
        }

        for (int i = 0; i < sample.Identities.Count; i++)
        {
            string ch = sample.Identities[i];
            GrayImage? reference = EffectiveReference(ch);
            double diff = reference == null ? double.NaN : GlyphComparer.Difference(sample.Segments[i].Patch, reference, out _);
            list.Add((ch, diff, sample.Segments[i].Rect));
        }

        message = $"{list.Count} 个字符已比对";
        return list;
    }
}
