using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.PaddleOcr;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Node;
using DP.LabelInspection.V2.Wpf.Workbench.Hosting;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using Microsoft.Win32;

namespace DP.LabelInspection.V2.Studio;

/// <summary>
/// 独立软件的宿主：本机字库目录、本机报告目录、ZXing 读码、PP-OCR ONNX 识别/检测，以及标准 Windows 对话框。
/// 换成流程软件里的节点宿主时，只需另写一个 <see cref="IWorkbenchHost"/>，界面不用改。
/// </summary>
public sealed class StudioHost : IWorkbenchHost, IDialogService, INodeEngineFactory, IDisposable
{
    private readonly ZxingBarcodeReader _barcode = new();
    private PpOcrRecognizer? _recognizer;
    private PpOcrDetector? _detector;
    private InspectionEngines? _engines;
    private OcrModelPaths _paths;
    private string _loadError = "";

    public StudioHost()
    {
        Glyphs = new GlyphLibraryStore(Path.Combine(App.DataDirectory, "glyphs"));
        ReportDirectory = Path.Combine(App.DataDirectory, "reports");
        ReviewDirectory = Path.Combine(App.DataDirectory, "review");
        TrendDirectory = Path.Combine(App.DataDirectory, "trends");
        (string? rec, string? det, string? dict) = PaddleOcrModelLocator.Locate();
        _paths = new OcrModelPaths(rec ?? "", dict ?? "", det ?? "");
    }

    public IDialogService Dialogs
    {
        get { return this; }
    }

    public GlyphLibraryStore Glyphs { get; }

    public string ReportDirectory { get; }

    public string ReviewDirectory { get; }

    public string? TrendDirectory { get; }

    public OcrModelPaths ModelPaths
    {
        get { return _paths; }
    }

    public INodeEngineFactory NodeEngines
    {
        get { return this; }
    }

    public string EngineStatus
    {
        get
        {
            string rec = _recognizer != null ? $"识别：{_recognizer.Name}（{_recognizer.ClassCount} 类）" : "识别：未加载（字符区域将报“引擎不可用”）";
            string det = _detector != null ? $"检测：{_detector.Name}" : "检测：未加载（自动分区使用形态学方法）";
            string err = _loadError.Length > 0 ? "\n上次加载失败：" + _loadError : "";
            return $"{rec}\n{det}\n读码：ZXing.Net\n字库目录：{Glyphs.Directory}{err}";
        }
    }

    /// <summary>一行摘要（状态栏用）。</summary>
    public string EngineSummary
    {
        get { return (_recognizer != null ? "OCR 已加载" : "OCR 未加载") + (_detector != null ? " · 文字检测已加载" : "") + " · ZXing"; }
    }

    public InspectionEngines CreateEngines()
    {
        return _engines ??= new InspectionEngines { BarcodeReader = _barcode, TextRecognizer = _recognizer, TextDetector = _detector, GlyphLibraries = Glyphs };
    }

    /// <summary>启动时自动加载：models/ 目录或环境变量里找到模型就加载，找不到不报错。</summary>
    public async Task TryAutoLoadAsync()
    {
        if (_paths.Recognizer.Length == 0 && _paths.Detector.Length == 0)
        {
            return;
        }

        try
        {
            await LoadModelsAsync(_paths);
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    public async Task LoadModelsAsync(OcrModelPaths paths)
    {
        string rec = paths.Recognizer.Trim();
        string dict = paths.Dictionary.Trim();
        string det = paths.Detector.Trim();
        try
        {
            (PpOcrRecognizer? r, PpOcrDetector? d) = await Task.Run(() =>
            {
                PpOcrRecognizer? newRec = rec.Length == 0 ? null : new PpOcrRecognizer(rec, dict.Length == 0 ? null : dict);
                try
                {
                    return (newRec, det.Length == 0 ? null : new PpOcrDetector(det));
                }
                catch
                {
                    newRec?.Dispose();
                    throw;
                }
            });

            // 新模型可用后才释放旧的：加载失败时继续用旧模型工作。
            _recognizer?.Dispose();
            _detector?.Dispose();
            _recognizer = r;
            _detector = d;
            _engines = null;
            _paths = new OcrModelPaths(rec, dict, det);
            _loadError = "";
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            throw;
        }
    }

    /// <summary>节点运行时：按配置包里已核验的资源路径新建一组引擎（节点 Dispose 时释放）。</summary>
    public InspectionEngines Create(LabelNodeConfig config, IReadOnlyDictionary<NodeResource, string> resolved)
    {
        string? PathOf(ENodeResourceKind kind)
        {
            return resolved.FirstOrDefault(kv => kv.Key.Kind == kind).Value;
        }

        string? rec = PathOf(ENodeResourceKind.OcrRecognizer);
        string? dict = PathOf(ENodeResourceKind.OcrDictionary);
        string? det = PathOf(ENodeResourceKind.OcrDetector);
        PpOcrRecognizer? recognizer = rec == null ? null : new PpOcrRecognizer(rec, dict);
        PpOcrDetector? detector;
        try
        {
            detector = det == null ? null : new PpOcrDetector(det);
        }
        catch
        {
            recognizer?.Dispose();
            throw;
        }

        return new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = recognizer, TextDetector = detector, GlyphLibraries = Glyphs };
    }

    public void Dispose()
    {
        _recognizer?.Dispose();
        _detector?.Dispose();
    }

    // ================= 对话框 =================

    private static Window? Owner
    {
        get { return Application.Current?.MainWindow; }
    }

    private static string ImageFilter
    {
        get { return "图像|" + string.Join(";", BitmapIO.ImageExtensions.Select(e => "*" + e)) + "|所有文件|*.*"; }
    }

    public string? PickImage(string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = ImageFilter };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string[] PickImages(string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = ImageFilter, Multiselect = true };
        return dlg.ShowDialog(Owner) == true ? dlg.FileNames : Array.Empty<string>();
    }

    public string? PickFolder(string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        return dlg.ShowDialog(Owner) == true ? dlg.FolderName : null;
    }

    public string? PickOpen(string filter, string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string? PickSave(string filter, string fileName)
    {
        var dlg = new SaveFileDialog { Filter = filter, FileName = fileName };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public bool Confirm(string message, string title)
    {
        return Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    public void ShowError(string message)
    {
        Show(message, "标签检测 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public void ShowInfo(string message)
    {
        Show(message, "标签检测 Studio", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        return Owner != null ? MessageBox.Show(Owner, message, title, buttons, icon) : MessageBox.Show(message, title, buttons, icon);
    }
}
