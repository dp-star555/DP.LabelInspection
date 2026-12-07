namespace DP.LabelInspection.V2.Engines;

/// <summary>
/// 一次装配的引擎集合。任何一个都可以为空：缺失时，依赖它的区域给出明确的 Error（引擎不可用），
/// 而不是崩溃或静默放行。引擎生命周期由宿主管理。
/// </summary>
public sealed class InspectionEngines
{
    public ITextRecognizer? TextRecognizer { get; init; }

    public ITextDetector? TextDetector { get; init; }

    public IBarcodeReader? BarcodeReader { get; init; }

    /// <summary>字库来源（单字比对）。</summary>
    public Glyphs.IGlyphLibraryProvider? GlyphLibraries { get; init; }
}
