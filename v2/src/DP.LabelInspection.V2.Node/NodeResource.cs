namespace DP.LabelInspection.V2.Node;

/// <summary>节点运行需要的外部资源种类。</summary>
public enum ENodeResourceKind
{
    /// <summary>文字识别模型（PP-OCR rec.onnx）。</summary>
    OcrRecognizer,

    /// <summary>识别字典（模型内含字典时可不需要）。</summary>
    OcrDictionary,

    /// <summary>文字检测模型（PP-OCR det.onnx，可选）。</summary>
    OcrDetector,

    /// <summary>单字字库的某一固定修订。</summary>
    GlyphLibrary,

    /// <summary>作者样张：只用于配置页预览与试运行，不参与正式运行。</summary>
    SampleImage,
}

/// <summary>
/// 一项外部资源：按固定位置/修订 + 内容摘要记录。运行前逐项核对摘要，缺失或不一致时节点准备失败，
/// 绝不回退到“开发目录里的最新版本”。
/// </summary>
public sealed class NodeResource
{
    public ENodeResourceKind Kind { get; set; }

    /// <summary>显示名。</summary>
    public string Name { get; set; } = "";

    /// <summary>文件路径；字库为字库 ID。</summary>
    public string Location { get; set; } = "";

    /// <summary>字库修订号；其他资源为 0。</summary>
    public int Revision { get; set; }

    /// <summary>小写十六进制 SHA-256。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>可选资源缺失时只提示，不阻止运行（如作者样张）。</summary>
    public bool Optional { get; set; }

    /// <summary>正式运行是否需要该资源。</summary>
    public bool UsedAtRuntime
    {
        get { return Kind != ENodeResourceKind.SampleImage; }
    }

    public override string ToString()
    {
        return Kind == ENodeResourceKind.GlyphLibrary ? $"{Name} {Location} r{Revision}" : $"{Name} {Location}";
    }
}
