using System;
using System.IO;
using System.Linq;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Tests.TestSupport;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

/// <summary>字库制作草稿：多张良品采集、逐字决定、发布新修订、用草稿试比对。</summary>
public sealed class GlyphDraftTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dpli-draft-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static (GrayImage Img, ImageRect Zone) Label(string text, int seed)
    {
        GrayImage img = LabelFactory.Blank(600, 200);
        ImageRect r = BitmapFont.Draw(img, text, 60, 60, 5);
        LabelFactory.AddNoise(img, 4, seed);
        return (img, r.Inflate(12, 12));
    }

    [Fact]
    public void New_library_accepts_new_characters_and_publishes()
    {
        (GrayImage img, ImageRect zone) = Label("AB12345", 1);
        GlyphSample s = GlyphSample.Analyze(img, zone, true, "AB12345", "OK_01");
        Assert.True(s.IsMatched, s.Message);

        var draft = new GlyphDraft(null);
        draft.AddSample(s);
        Assert.All(draft.Candidates.Values, c => Assert.Equal(EGlyphCandidateState.New, c.State));
        Assert.Equal((7, 0, 0), draft.PendingChanges());

        var store = new GlyphLibraryStore(_dir);
        (var glyphs, var remove) = draft.BuildPublish();
        GlyphLibrary lib = store.Publish("F", "字体", draft.BaseRevision, glyphs, remove);
        Assert.Equal(1, lib.Revision);
        Assert.Equal(7, lib.Glyphs.Count);
    }

    [Fact]
    public void Second_good_sample_is_consistent_and_same_as_reference()
    {
        var store = new GlyphLibraryStore(_dir);
        (GrayImage a, ImageRect za) = Label("AB12345", 1);
        var d1 = new GlyphDraft(null);
        d1.AddSample(GlyphSample.Analyze(a, za, true, "AB12345", "OK_01"));
        (var g1, var r1) = d1.BuildPublish();
        GlyphLibrary lib = store.Publish("F", "字体", 0, g1, r1);

        (GrayImage b, ImageRect zb) = Label("12345AB", 2);
        var d2 = new GlyphDraft(lib);
        d2.AddSample(GlyphSample.Analyze(b, zb, true, "12345AB", "OK_02"));
        (GrayImage c, ImageRect zc) = Label("54321", 3);
        d2.AddSample(GlyphSample.Analyze(c, zc, true, "54321", "OK_03"));
        Assert.All(d2.Candidates.Values, x => Assert.Equal(EGlyphCandidateState.Same, x.State));
        Assert.All(d2.Candidates.Values.Where(x => x.Occurrences > 1), x => Assert.True(x.WorstSpread < 0.05, $"{x.Char} spread {x.WorstSpread:P1}"));
        Assert.Equal((0, 0, 0), d2.PendingChanges());
    }

    [Fact]
    public void Changed_glyph_needs_confirmation_then_replaces()
    {
        var store = new GlyphLibraryStore(_dir);
        (GrayImage a, ImageRect za) = Label("AB12345", 1);
        var d1 = new GlyphDraft(null);
        d1.AddSample(GlyphSample.Analyze(a, za, true, "AB12345", "OK_01"));
        (var g1, var r1) = d1.BuildPublish();
        GlyphLibrary lib = store.Publish("F", "字体", 0, g1, r1);

        // 新样张里的“1”被换成更粗的写法（模拟换字体/打印头）。
        (GrayImage b, ImageRect zb) = Label("AB12345", 2);
        int charW = 6 * 5;
        ImageRect one = new ImageRect(za.X + 12 + (2 * charW), za.Y + 12, 25, 35);
        LabelFactory.FillRect(b, new ImageRect(one.X + 6, one.Y, 14, one.Height), 20);
        var d2 = new GlyphDraft(lib, 0.03);
        d2.AddSample(GlyphSample.Analyze(b, zb, true, "AB12345", "OK_NEW"));
        GlyphCandidate changed = d2.Candidates["1"];
        Assert.Equal(EGlyphCandidateState.Changed, changed.State);
        Assert.Equal(EGlyphDecision.Keep, d2.DecisionFor("1"));

        d2.SetDecision("1", EGlyphDecision.Accept);
        d2.SetDecision("5", EGlyphDecision.Remove);
        Assert.Equal((0, 1, 1), d2.PendingChanges());
        (var g2, var r2) = d2.BuildPublish();
        GlyphLibrary lib2 = store.Publish("F", "字体", d2.BaseRevision, g2, r2);
        Assert.Equal(2, lib2.Revision);
        Assert.Null(lib2.Find("5"));
        Assert.Equal("OK_NEW", lib2.Find("1")!.Source);
        Assert.NotNull(store.Get("F", 1)!.Find("5")); // 旧修订不变
    }

    [Fact]
    public void Mismatched_sample_is_rejected_with_reason()
    {
        (GrayImage img, ImageRect zone) = Label("AB12345", 1);
        GlyphSample s = GlyphSample.Analyze(img, zone, true, "AB1234", "OK_01");
        Assert.False(s.IsMatched);
        Assert.Contains("7 个字符块", s.Message);
        Assert.Throws<InvalidOperationException>(() => new GlyphDraft(null).AddSample(s));
    }

    [Fact]
    public void Trial_compare_uses_draft_and_flags_damage()
    {
        (GrayImage a, ImageRect za) = Label("AB12345", 1);
        var draft = new GlyphDraft(null);
        draft.AddSample(GlyphSample.Analyze(a, za, true, "AB12345", "OK_01"));

        (GrayImage bad, ImageRect zb) = Label("AB12345", 9);
        int charW = 6 * 5;
        LabelFactory.FillRect(bad, new ImageRect(zb.X + 12 + (2 * charW) + 10, zb.Y + 12 + 12, 5, 12), 235);
        var rows = draft.Compare(GlyphSample.Analyze(bad, zb, true, "AB12345", "NG"), out string msg);
        Assert.Equal(7, rows.Count);
        (string ch, double worst, _) = rows.OrderByDescending(r => r.Difference).First();
        Assert.Equal("1", ch);
        Assert.True(worst > 0.06, $"差异 {worst:P1}；{msg}");
    }
}
