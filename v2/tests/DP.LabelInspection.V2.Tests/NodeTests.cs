using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Node;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Tests.TestSupport;
using DP.LabelInspection.V2.Zones;
using Xunit;

namespace DP.LabelInspection.V2.Tests;

public sealed class NodeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dpli-node-" + Guid.NewGuid().ToString("N"));

    public NodeTests()
    {
        Directory.CreateDirectory(_dir);
    }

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

    private sealed class TestFactory : INodeEngineFactory
    {
        public IReadOnlyDictionary<NodeResource, string>? Resolved { get; private set; }

        public InspectionEngines Create(LabelNodeConfig config, IReadOnlyDictionary<NodeResource, string> resolved)
        {
            Resolved = resolved;
            return TestEngines.Create();
        }
    }

    private static InspectionRecipe Recipe(StandardLayout l)
    {
        var recipe = new InspectionRecipe { Name = "node", ImageWidth = 900, ImageHeight = 600, ZoningMode = EZoningMode.Manual };
        recipe.Zones.Add(new Zone { Id = "bar", Name = "条码", Kind = EZoneKind.Barcode1D, Rect = l.Barcode.Inflate(6, 4) });
        recipe.Zones.Add(new Zone { Id = "qr", Name = "QR", Kind = EZoneKind.QrCode, Rect = l.Qr.Inflate(8, 8) });
        recipe.Bindings.Add(new FieldBinding { TargetZoneId = "bar", SourceKey = "PartNo" });
        return recipe;
    }

    [Fact]
    public async Task Node_captures_review_cases_for_the_review_loop()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        string reviewDir = Path.Combine(_dir, "review");
        var config = new LabelNodeConfig { Recipe = Recipe(l), ReviewCapture = new ReviewCaptureSettings { Enabled = true, Directory = reviewDir, IncludeFail = true } };
        Assert.Empty(config.Validate());
        using var node = new LabelInspectionNode(new TestFactory(), new FileResourceResolver(null));
        node.Prepare(config);

        await node.ExecuteAsync(new LabelNodeInputs(img, new JobData("J1", new Dictionary<string, string> { ["PartNo"] = "AB12345" }), "C-1"));
        Assert.Empty(new Review.ReviewStore(reviewDir).List());

        await node.ExecuteAsync(new LabelNodeInputs(img, new JobData("J2", new Dictionary<string, string> { ["PartNo"] = "XX99999" }), "C-2"));
        Review.ReviewCase c = Assert.Single(new Review.ReviewStore(reviewDir).List());
        Assert.Equal(EVerdict.Fail, c.Verdict);
        Assert.Equal(config.ComputeDigest(), c.ConfigDigest);
        Assert.Contains("C-2", c.Source);
        Assert.True(File.Exists(Path.Combine(reviewDir, c.ImageFile)));
        Assert.Null(node.LastCaptureError);

        config.ReviewCapture.Directory = "";
        Assert.NotEmpty(config.Validate());
    }

    [Fact]
    public void Config_round_trips_and_digest_is_stable()
    {
        (_, StandardLayout l) = LabelFactory.Standard();
        var config = new LabelNodeConfig { Recipe = Recipe(l), Note = "试" };
        string json = config.Serialize();
        LabelNodeConfig back = LabelNodeConfig.Deserialize(json);
        Assert.Equal(config.ComputeDigest(), back.ComputeDigest());
        Assert.Equal(2, back.Recipe.Zones.Count);

        back.Recipe.Zones[0].Name = "改";
        Assert.NotEqual(config.ComputeDigest(), back.ComputeDigest());
    }

    [Fact]
    public void Newer_config_version_is_rejected()
    {
        string json = new LabelNodeConfig { Version = LabelNodeConfig.CurrentVersion + 1 }.Serialize();
        Assert.Throws<NotSupportedException>(() => LabelNodeConfig.Deserialize(json));
    }

    [Fact]
    public void Clone_is_independent_draft()
    {
        (_, StandardLayout l) = LabelFactory.Standard();
        var config = new LabelNodeConfig { Recipe = Recipe(l) };
        LabelNodeConfig draft = config.Clone();
        draft.Recipe.Zones.Clear();
        Assert.Equal(2, config.Recipe.Zones.Count);
    }

    [Fact]
    public async Task Prepared_node_runs_and_splits_contract_checks_and_verdict()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        var config = new LabelNodeConfig { Recipe = Recipe(l) };
        using var node = new LabelInspectionNode(new TestFactory(), new FileResourceResolver(null));
        node.Prepare(config);

        LabelNodeOutputs ok = await node.ExecuteAsync(new LabelNodeInputs(img, new JobData("J1", new Dictionary<string, string> { ["PartNo"] = "AB12345" }), "C-1"));
        Assert.Equal(EVerdict.Pass, ok.Verdict);
        Assert.True(ok.ChecksComplete);
        Assert.Equal(new[] { "AB12345" }, ok.Readings["条码"]);
        Assert.Equal(new[] { "SN-0001" }, ok.Readings["QR"]);
        Assert.Equal(config.ComputeDigest(), ok.ConfigDigest);
        Assert.Equal("C-1", ok.CycleId);
        Assert.Equal(EVerdict.Pass, ok.Get(NodePorts.Verdict));
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<Trends.TrendAlert>>(ok.Get(NodePorts.QualityAlerts)));
        Assert.Contains(NodePorts.All, p => p.Key == NodePorts.QualityAlerts);

        LabelNodeOutputs ng = await node.ExecuteAsync(new LabelNodeInputs(img, new JobData("J2", new Dictionary<string, string> { ["PartNo"] = "XX99999" })));
        Assert.Equal(EVerdict.Fail, ng.Verdict);
        Assert.True(ng.ChecksComplete); // 发现不一致 ≠ 检查未完成
    }

    [Fact]
    public async Task Missing_engine_is_incomplete_not_a_print_defect()
    {
        (GrayImage img, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = Recipe(l);
        recipe.Zones.Add(new Zone { Id = "txt", Name = "文字", Kind = EZoneKind.Text, Rect = l.Line2.Inflate(6, 6) });
        var noOcr = new NoOcrFactory();
        using var node = new LabelInspectionNode(noOcr, new FileResourceResolver(null));
        node.Prepare(new LabelNodeConfig { Recipe = recipe });
        LabelNodeOutputs o = await node.ExecuteAsync(new LabelNodeInputs(img, new JobData("J1", new Dictionary<string, string> { ["PartNo"] = "AB12345" })));
        Assert.False(o.ChecksComplete);
        Assert.Contains(o.IncompleteChecks, s => s.StartsWith("ocr_unavailable", StringComparison.Ordinal));
    }

    private sealed class NoOcrFactory : INodeEngineFactory
    {
        public InspectionEngines Create(LabelNodeConfig config, IReadOnlyDictionary<NodeResource, string> resolved)
        {
            return new InspectionEngines { BarcodeReader = new Engines.ZXing.ZxingBarcodeReader() };
        }
    }

    [Fact]
    public void Glyph_library_is_pinned_by_revision_and_digest()
    {
        var store = new GlyphLibraryStore(Path.Combine(_dir, "glyphs"));
        GrayImage patch = LabelFactory.Blank(20, 30);
        store.Publish("FONT", "字体", 0, new[] { new GlyphReference { Char = "A", Image = ImageOps.EncodeReference(patch) } });
        (_, StandardLayout l) = LabelFactory.Standard();
        InspectionRecipe recipe = Recipe(l);
        recipe.Zones[0].Options.GlyphLibraryId = "FONT";
        recipe.Zones[0].Options.GlyphLibraryRevision = 1;

        var bare = new LabelNodeConfig { Recipe = recipe };
        Assert.Contains(bare.Validate(), e => e.Contains("FONT r1"));

        LabelNodeConfig config = LabelNodeConfigBuilder.Build(recipe, store);
        Assert.Empty(config.Validate());
        NodeResource res = config.Resources.Single(r => r.Kind == ENodeResourceKind.GlyphLibrary);
        Assert.Equal(1, res.Revision);
        Assert.Equal(64, res.Sha256.Length);

        // 发布 r2 不影响固定在 r1 的配置。
        store.Publish("FONT", "字体", 1, new[] { new GlyphReference { Char = "B", Image = ImageOps.EncodeReference(patch) } });
        var factory = new TestFactory();
        using var node = new LabelInspectionNode(factory, new FileResourceResolver(store));
        node.Prepare(config);
        Assert.EndsWith("FONT.r1.json", factory.Resolved![res]);
    }

    [Fact]
    public void Tampered_or_missing_resource_faults_prepare()
    {
        string model = Path.Combine(_dir, "rec.onnx");
        File.WriteAllBytes(model, new byte[] { 1, 2, 3 });
        (_, StandardLayout l) = LabelFactory.Standard();
        LabelNodeConfig config = LabelNodeConfigBuilder.Build(Recipe(l), null, recModel: model);
        using var node = new LabelInspectionNode(new TestFactory(), new FileResourceResolver(null));
        node.Prepare(config);

        File.WriteAllBytes(model, new byte[] { 9, 9, 9 });
        NodeFaultException changed = Assert.Throws<NodeFaultException>(() => node.Prepare(config));
        Assert.Equal("resource_missing", changed.Code);
        Assert.Contains("内容不一致", changed.Message);

        File.Delete(model);
        Assert.Throws<NodeFaultException>(() => node.Prepare(config));
    }

    [Fact]
    public void Optional_sample_image_missing_does_not_fault()
    {
        (_, StandardLayout l) = LabelFactory.Standard();
        LabelNodeConfig config = LabelNodeConfigBuilder.Build(Recipe(l), null);
        config.Resources.Add(new NodeResource { Kind = ENodeResourceKind.SampleImage, Name = "样张", Location = Path.Combine(_dir, "none.bmp"), Optional = true });
        using var node = new LabelInspectionNode(new TestFactory(), new FileResourceResolver(null));
        IReadOnlyList<NodeResourceStatus> status = node.Prepare(config);
        Assert.False(status.Single().Verified);
    }

    [Fact]
    public async Task Execute_before_prepare_is_a_fault()
    {
        using var node = new LabelInspectionNode(new TestFactory(), new FileResourceResolver(null));
        await Assert.ThrowsAsync<NodeFaultException>(() => node.ExecuteAsync(new LabelNodeInputs(LabelFactory.Blank())));
    }

    [Fact]
    public void Ports_cover_inputs_and_outputs()
    {
        Assert.Equal(4, NodePorts.All.Count(p => p.Direction == EPortDirection.Input));
        Assert.Contains(NodePorts.All, p => p.Key == NodePorts.ChecksComplete);
        Assert.Equal(NodePorts.All.Count, NodePorts.All.Select(p => p.Key).Distinct().Count());
    }
}

/// <summary>工程依赖方向：通用控件不认识检测内核；内核与节点不引用任何 UI。</summary>
public sealed class ProjectLayeringTests
{
    private static string SrcDir()
    {
        string? d = AppContext.BaseDirectory;
        while (d != null && !Directory.Exists(Path.Combine(d, "src", "DP.LabelInspection.V2.Core")))
        {
            d = Path.GetDirectoryName(d);
        }

        return Path.Combine(d ?? throw new DirectoryNotFoundException("找不到 v2/src"), "src");
    }

    private static (string[] Refs, XDocument Doc) Load(string project)
    {
        XDocument doc = XDocument.Load(Path.Combine(SrcDir(), project, project + ".csproj"));
        string[] refs = doc.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension((string)e.Attribute("Include")!)).ToArray();
        return (refs, doc);
    }

    [Theory]
    [InlineData("DP.LabelInspection.V2.Wpf.Controls", new string[0])]
    [InlineData("DP.LabelInspection.V2.Core", new string[0])]
    [InlineData("DP.LabelInspection.V2.Node", new[] { "DP.LabelInspection.V2.Core" })]
    [InlineData("DP.LabelInspection.V2.Wpf.Workbench", new[] { "DP.LabelInspection.V2.Core", "DP.LabelInspection.V2.Node", "DP.LabelInspection.V2.Wpf.Controls" })]
    public void Project_references_point_inward_only(string project, string[] allowed)
    {
        (string[] refs, _) = Load(project);
        Assert.All(refs, r => Assert.Contains(r, allowed));
    }

    [Theory]
    [InlineData("DP.LabelInspection.V2.Core")]
    [InlineData("DP.LabelInspection.V2.Node")]
    public void Headless_layers_do_not_use_wpf(string project)
    {
        (_, XDocument doc) = Load(project);
        Assert.DoesNotContain(doc.Descendants("UseWPF"), e => e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(doc.Descendants("TargetFramework"), e => e.Value.Contains("windows", StringComparison.OrdinalIgnoreCase));
    }
}
