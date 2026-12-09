using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Node;

namespace DP.LabelInspection.V2.Wpf.Workbench.Hosting;

/// <summary>OCR 模型文件位置。</summary>
public sealed record OcrModelPaths(string Recognizer, string Dictionary, string Detector);

/// <summary>文件/消息对话框（宿主可换成自己的样式，或在节点宿主里改为流程设计器的对话框）。</summary>
public interface IDialogService
{
    string? PickImage(string title);

    string[] PickImages(string title);

    string? PickFolder(string title);

    string? PickOpen(string filter, string title);

    string? PickSave(string filter, string fileName);

    bool Confirm(string message, string title);

    void ShowError(string message);

    void ShowInfo(string message);
}

/// <summary>
/// 工作台对宿主的全部依赖。Workbench 不引用任何具体引擎（ZXing、ONNX），由宿主实现：
/// 独立软件用本机模型和本机字库目录；流程节点宿主可以改为工程资源目录。
/// </summary>
public interface IWorkbenchHost
{
    IDialogService Dialogs { get; }

    /// <summary>本机字库仓库。</summary>
    GlyphLibraryStore Glyphs { get; }

    /// <summary>报告自动存档目录。</summary>
    string ReportDirectory { get; }

    /// <summary>复核队列目录（工作台检测出“复核”的样本存放处）。</summary>
    string ReviewDirectory { get; }

    /// <summary>质量趋势状态目录；null 表示只在内存中记录（关闭后重新建立基线）。</summary>
    string? TrendDirectory
    {
        get { return null; }
    }

    /// <summary>当前加载的识别引擎（每次调用返回同一组引擎实例，直到重新加载模型）。</summary>
    InspectionEngines CreateEngines();

    OcrModelPaths ModelPaths { get; }

    /// <summary>引擎状态（多行文字）。</summary>
    string EngineStatus { get; }

    /// <summary>加载/重新加载 OCR 模型；失败时保留旧模型并抛出异常。</summary>
    Task LoadModelsAsync(OcrModelPaths paths);

    /// <summary>节点运行时用的引擎工厂（按已核验的资源路径创建）。</summary>
    INodeEngineFactory NodeEngines { get; }
}
