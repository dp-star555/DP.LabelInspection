using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.PaddleOcr;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Converters;
using DP.LabelInspection.V2.Wpf.Imaging;
using DP.LabelInspection.V2.Wpf.Infrastructure;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;
using Microsoft.Win32;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>
/// 工作台主视图模型。所有耗时操作在后台执行并可取消；任何异常都只更新状态栏/弹窗，不让程序退出。
/// 检测期间锁定配方编辑，避免检测依据在运行中被修改（检测使用配方快照）。
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly JobDataQueue _queue = new();
    private InspectionRecipe _recipe = new();
    private string? _recipePath;
    private GrayImage? _gray;
    private BitmapSource? _image;
    private string? _imagePath;
    private ZoneViewModel? _selectedZone;
    private BindingViewModel? _selectedBinding;
    private InspectionReport? _report;
    private string _status = "就绪";
    private bool _isBusy;
    private CancellationTokenSource? _cts;
    private PpOcrRecognizer? _recognizer;
    private PpOcrDetector? _detector;
    private string _recModelPath = "";
    private string _recDictPath = "";
    private string _detModelPath = "";
    private string _engineStatus = "";
    private string _jobText = "PartNo=\nLot=\nSerial=";
    private string _jobId = "";
    private bool _useQueue;
    private bool _dirty;
    private double _zoom = 1;
    private ResultRow? _selectedResult;

    public MainViewModel()
    {
        Zones.CollectionChanged += (_, _) => Raise(nameof(ZoneIdsForBinding));
        OpenImageCommand = new AsyncRelayCommand(OpenImageAsync, ShowError, () => !IsBusy);
        OpenRecipeCommand = new RelayCommand(OpenRecipe, () => !IsBusy);
        SaveRecipeCommand = new RelayCommand(() => SaveRecipe(false), () => !IsBusy);
        SaveRecipeAsCommand = new RelayCommand(() => SaveRecipe(true), () => !IsBusy);
        NewRecipeCommand = new RelayCommand(NewRecipe, () => !IsBusy);
        RunCommand = new AsyncRelayCommand(RunAsync, ShowError, () => !IsBusy && _gray != null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        AutoZoneCommand = new AsyncRelayCommand(AutoZoneAsync, ShowError, () => !IsBusy && _gray != null);
        DeleteZoneCommand = new RelayCommand(DeleteSelectedZone, () => !IsBusy && SelectedZone != null);
        DuplicateZoneCommand = new RelayCommand(DuplicateSelectedZone, () => !IsBusy && SelectedZone != null);
        CaptureReferenceCommand = new RelayCommand(CaptureReference, () => !IsBusy && SelectedZone != null && _gray != null);
        SetAnchorCommand = new RelayCommand(SetAnchorFromSelection, () => !IsBusy && SelectedZone != null && _gray != null);
        ClearAnchorCommand = new RelayCommand(ClearAnchor, () => !IsBusy && _recipe.Anchor.Enabled);
        AddBindingCommand = new RelayCommand(AddBinding, () => !IsBusy);
        RemoveBindingCommand = new RelayCommand(RemoveBinding, () => !IsBusy && SelectedBinding != null);
        LoadModelsCommand = new AsyncRelayCommand(LoadModelsAsync, ShowError, () => !IsBusy);
        BrowseRecCommand = new RelayCommand(() => Browse(p => RecModelPath = p, "ONNX 模型|*.onnx"));
        BrowseDictCommand = new RelayCommand(() => Browse(p => RecDictPath = p, "字典|*.txt"));
        BrowseDetCommand = new RelayCommand(() => Browse(p => DetModelPath = p, "ONNX 模型|*.onnx"));
        EnqueueJobCommand = new RelayCommand(EnqueueJob);
        ClearQueueCommand = new RelayCommand(() =>
        {
            _queue.Clear();
            RefreshQueue();
        });
        ExportReportCommand = new RelayCommand(ExportReport, () => _report != null);
        BatchCommand = new AsyncRelayCommand(BatchAsync, ShowError, () => !IsBusy);
        ZoomInCommand = new RelayCommand(() => Zoom = Math.Min(8, Zoom * 1.25));
        ZoomOutCommand = new RelayCommand(() => Zoom = Math.Max(0.05, Zoom / 1.25));
        ZoomFitCommand = new RelayCommand(() => FitRequested?.Invoke(this, EventArgs.Empty));
        Zoom1Command = new RelayCommand(() => Zoom = 1);

        (string? rec, string? det, string? dict) = PaddleOcrModelLocator.Locate();
        _recModelPath = rec ?? "";
        _detModelPath = det ?? "";
        _recDictPath = dict ?? "";
        UpdateEngineStatus();
        InitializeQualityFeatures();
    }

    /// <summary>界面请求“适应窗口”。</summary>
    public event EventHandler? FitRequested;

    public ObservableCollection<ZoneViewModel> Zones { get; } = new();

    public ObservableCollection<BindingViewModel> Bindings { get; } = new();

    public BulkObservableCollection<ResultRow> Results { get; } = new();

    public BulkObservableCollection<OverlayMarker> Overlays { get; } = new();

    public BulkObservableCollection<MetricRow> SelectedMetrics { get; } = new();

    public ObservableCollection<string> QueueItems { get; } = new();

    public ObservableCollection<string> Warnings { get; } = new();

    public static EZoneKind[] ZoneKinds { get; } = Enum.GetValues<EZoneKind>();

    public static EGrade[] Grades { get; } = Enum.GetValues<EGrade>().Reverse().ToArray();

    public static EZoningMode[] ZoningModes { get; } = Enum.GetValues<EZoningMode>();

    public static EMatchMode[] MatchModes { get; } = Enum.GetValues<EMatchMode>();

    public static EBindingSource[] BindingSources { get; } = Enum.GetValues<EBindingSource>();

    public static EBarcodeSymbology[] Symbologies { get; } = Enum.GetValues<EBarcodeSymbology>();

    public static EVerdict[] Verdicts { get; } = Enum.GetValues<EVerdict>();

    public IEnumerable<string> ZoneIdsForBinding
    {
        get { return new[] { BindingViewModel.AutoTarget }.Concat(Zones.Select(z => z.Id)); }
    }

    public ICommand OpenImageCommand { get; }

    public ICommand OpenRecipeCommand { get; }

    public ICommand SaveRecipeCommand { get; }

    public ICommand SaveRecipeAsCommand { get; }

    public ICommand NewRecipeCommand { get; }

    public ICommand RunCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand AutoZoneCommand { get; }

    public ICommand DeleteZoneCommand { get; }

    public ICommand DuplicateZoneCommand { get; }

    public ICommand CaptureReferenceCommand { get; }

    public ICommand SetAnchorCommand { get; }

    public ICommand ClearAnchorCommand { get; }

    public ICommand AddBindingCommand { get; }

    public ICommand RemoveBindingCommand { get; }

    public ICommand LoadModelsCommand { get; }

    public ICommand BrowseRecCommand { get; }

    public ICommand BrowseDictCommand { get; }

    public ICommand BrowseDetCommand { get; }

    public ICommand EnqueueJobCommand { get; }

    public ICommand ClearQueueCommand { get; }

    public ICommand ExportReportCommand { get; }

    public ICommand BatchCommand { get; }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    public ICommand ZoomFitCommand { get; }

    public ICommand Zoom1Command { get; }

    public BitmapSource? Image
    {
        get { return _image; }
        private set
        {
            Set(ref _image, value);
            Raise(nameof(ImageWidth));
            Raise(nameof(ImageHeight));
        }
    }

    public double ImageWidth
    {
        get { return _image?.PixelWidth ?? 800; }
    }

    public double ImageHeight
    {
        get { return _image?.PixelHeight ?? 600; }
    }

    public double Zoom
    {
        get { return _zoom; }
        set { Set(ref _zoom, Math.Clamp(value, 0.05, 8)); }
    }

    public string Title
    {
        get { return $"标签检测 V2 - {_recipe.Name}{(_dirty ? " *" : "")}{(_recipePath != null ? "  [" + Path.GetFileName(_recipePath) + "]" : "")}"; }
    }

    public string RecipeName
    {
        get { return _recipe.Name; }
        set
        {
            _recipe.Name = value;
            MarkDirty();
            Raise();
        }
    }

    public EZoningMode ZoningMode
    {
        get { return _recipe.ZoningMode; }
        set
        {
            _recipe.ZoningMode = value;
            MarkDirty();
            Raise();
            Raise(nameof(ModeHint));
        }
    }

    public string ModeHint
    {
        get
        {
            return _recipe.ZoningMode switch
            {
                EZoningMode.Manual => "人工划区：只检测画出的区域；绑定可指定区域。",
                EZoningMode.Auto => "自动分区：不划区，每张图自动找出码/文字/图形；下发字段按内容自动配对，忽略区仍生效。",
                _ => "混合：人工区按配置检测，其余位置自动分区补充（可发现区域外的多余内容/污点）。",
            };
        }
    }

    public bool AnchorEnabled
    {
        get { return _recipe.Anchor.Enabled; }
    }

    public string AnchorText
    {
        get { return _recipe.Anchor.Enabled ? $"锚点 {_recipe.Anchor.Rect}  搜索±{_recipe.Anchor.SearchRadius}px" : "未设置锚点（标签位置固定时可不设）"; }
    }

    public int AnchorSearchRadius
    {
        get { return _recipe.Anchor.SearchRadius; }
        set
        {
            _recipe.Anchor.SearchRadius = Math.Clamp(value, 1, 500);
            MarkDirty();
            Raise();
            Raise(nameof(AnchorText));
        }
    }

    public EVerdict MissingJobDataVerdict
    {
        get { return _recipe.Policy.MissingJobData; }
        set
        {
            _recipe.Policy.MissingJobData = value;
            MarkDirty();
            Raise();
        }
    }

    public EVerdict UnmatchedObjectVerdict
    {
        get { return _recipe.AutoZoning.UnmatchedObjectVerdict; }
        set
        {
            _recipe.AutoZoning.UnmatchedObjectVerdict = value;
            MarkDirty();
            Raise();
        }
    }

    public int StrayInkArea
    {
        get { return _recipe.AutoZoning.StrayInkArea; }
        set
        {
            _recipe.AutoZoning.StrayInkArea = Math.Max(0, value);
            MarkDirty();
            Raise();
        }
    }

    public EGrade AutoMinGrade
    {
        get { return _recipe.AutoZoning.DefaultMinGrade; }
        set
        {
            _recipe.AutoZoning.DefaultMinGrade = value;
            MarkDirty();
            Raise();
        }
    }

    public int ZoneTimeoutMs
    {
        get { return _recipe.Policy.ZoneTimeoutMs; }
        set
        {
            _recipe.Policy.ZoneTimeoutMs = Math.Max(0, value);
            MarkDirty();
            Raise();
        }
    }

    public ZoneViewModel? SelectedZone
    {
        get { return _selectedZone; }
        set
        {
            if (_selectedZone != null)
            {
                _selectedZone.IsSelected = false;
            }

            Set(ref _selectedZone, value);
            if (value != null)
            {
                value.IsSelected = true;
            }

            ShowMetricsFor(value?.Id);
            Raise(nameof(HasSelection));
        }
    }

    public bool HasSelection
    {
        get { return _selectedZone != null; }
    }

    public BindingViewModel? SelectedBinding
    {
        get { return _selectedBinding; }
        set { Set(ref _selectedBinding, value); }
    }

    public ResultRow? SelectedResult
    {
        get { return _selectedResult; }
        set
        {
            Set(ref _selectedResult, value);
            if (value?.ZoneId != null)
            {
                ZoneViewModel? z = Zones.FirstOrDefault(z => z.Id == value.ZoneId);
                if (z != null)
                {
                    SelectedZone = z;
                }
                else
                {
                    ShowMetricsFor(value.ZoneId);
                }
            }
        }
    }

    public InspectionReport? Report
    {
        get { return _report; }
        private set
        {
            Set(ref _report, value);
            Raise(nameof(VerdictText));
            Raise(nameof(VerdictBrush));
            Raise(nameof(ReportSummary));
        }
    }

    public string VerdictText
    {
        get { return _report == null ? "—" : VerdictToTextConverter.For(_report.Verdict); }
    }

    public Brush VerdictBrush
    {
        get { return VerdictToBrushConverter.For(_report?.Verdict); }
    }

    public string ReportSummary
    {
        get
        {
            if (_report == null)
            {
                return "尚未检测";
            }

            int ng = _report.Zones.Count(z => z.Verdict >= EVerdict.Fail) + _report.Bindings.Count(b => b.Verdict >= EVerdict.Fail);
            return $"{_report.Zones.Count} 个区域 · {_report.Bindings.Count} 项绑定 · {ng} 项NG · {_report.ElapsedMs:F0} ms · 偏移({_report.OffsetX},{_report.OffsetY}) · 成像对比度 {_report.ImageQuality.Contrast:F0}%";
        }
    }

    public string Status
    {
        get { return _status; }
        set { Set(ref _status, value); }
    }

    private string _timingText = "";

    /// <summary>最近一次检测的各阶段耗时（状态栏悬停显示），用于现场定位慢在哪一步。</summary>
    public string TimingText
    {
        get { return _timingText; }
        private set { Set(ref _timingText, value); }
    }

    public bool IsBusy
    {
        get { return _isBusy; }
        private set
        {
            Set(ref _isBusy, value);
            Raise(nameof(IsEditable));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsEditable
    {
        get { return !_isBusy; }
    }

    public string RecModelPath
    {
        get { return _recModelPath; }
        set { Set(ref _recModelPath, value); }
    }

    public string RecDictPath
    {
        get { return _recDictPath; }
        set { Set(ref _recDictPath, value); }
    }

    public string DetModelPath
    {
        get { return _detModelPath; }
        set { Set(ref _detModelPath, value); }
    }

    public string EngineStatus
    {
        get { return _engineStatus; }
        private set { Set(ref _engineStatus, value); }
    }

    public string JobText
    {
        get { return _jobText; }
        set { Set(ref _jobText, value); }
    }

    public string JobId
    {
        get { return _jobId; }
        set { Set(ref _jobId, value); }
    }

    public bool UseQueue
    {
        get { return _useQueue; }
        set { Set(ref _useQueue, value); }
    }

    private LabelInspector? _inspector;

    /// <summary>
    /// 复用同一个检测器（不是每次检测新建）：它会记住现场的摆放方向等自适应状态，稳定后不再重复判断。
    /// 引擎变化（加载模型、切换字形库）时重建。
    /// </summary>
    private LabelInspector Inspector
    {
        get { return _inspector ??= new LabelInspector(CreateEngines()); }
    }

    private void InvalidateInspector()
    {
        _inspector = null;
    }

    public InspectionEngines CreateEngines()
    {
        return new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = _recognizer, TextDetector = _detector, GlyphLibraries = _glyphStore };
    }

    /// <summary>启动时自动加载已找到的模型（失败只提示，不阻止使用读码/质量功能）。</summary>
    public async Task InitializeAsync()
    {
        if (!string.IsNullOrEmpty(RecModelPath))
        {
            try
            {
                await LoadModelsAsync();
            }
            catch (Exception ex)
            {
                Status = "模型自动加载失败：" + ex.Message;
            }
        }
    }

    // ---------------- 区域编辑（画布调用） ----------------

    public ZoneViewModel AddZone(ImageRect rect, EZoneKind kind = EZoneKind.Auto)
    {
        int n = Zones.Count + 1;
        while (Zones.Any(z => z.Id == "z" + n))
        {
            n++;
        }

        var zone = new Zone { Id = "z" + n, Name = "区域" + n, Rect = rect, Kind = kind };
        _recipe.Zones.Add(zone);
        ZoneViewModel vm = Attach(zone);
        SelectedZone = vm;
        MarkDirty();
        return vm;
    }

    public void ZoneGeometryChanged()
    {
        MarkDirty();
    }

    private ZoneViewModel Attach(Zone zone)
    {
        var vm = new ZoneViewModel(zone);
        vm.Edited += (_, _) =>
        {
            MarkDirty();
            vm.ClearResult();
        };
        Zones.Add(vm);
        return vm;
    }

    private void DeleteSelectedZone()
    {
        ZoneViewModel? z = SelectedZone;
        if (z == null)
        {
            return;
        }

        int bound = _recipe.Bindings.Count(b => b.TargetZoneId == z.Id || (b.Source == EBindingSource.Zone && b.SourceKey == z.Id));
        if (bound > 0 && MessageBox.Show($"有 {bound} 条绑定引用该区域，删除区域将同时删除这些绑定。继续？", "删除区域", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        foreach (BindingViewModel b in Bindings.Where(b => b.Model.TargetZoneId == z.Id || (b.Model.Source == EBindingSource.Zone && b.Model.SourceKey == z.Id)).ToList())
        {
            Bindings.Remove(b);
            _recipe.Bindings.Remove(b.Model);
        }

        _recipe.Zones.Remove(z.Model);
        Zones.Remove(z);
        SelectedZone = null;
        MarkDirty();
    }

    private void DuplicateSelectedZone()
    {
        ZoneViewModel? src = SelectedZone;
        if (src == null)
        {
            return;
        }

        Zone copy = src.Model.Clone();
        int n = Zones.Count + 1;
        while (Zones.Any(z => z.Id == "z" + n))
        {
            n++;
        }

        copy.Id = "z" + n;
        copy.Name = src.Name + "-副本";
        copy.Rect = copy.Rect.Offset(0, copy.Rect.Height + 6);
        _recipe.Zones.Add(copy);
        SelectedZone = Attach(copy);
        MarkDirty();
    }

    private void CaptureReference()
    {
        if (SelectedZone == null || _gray == null)
        {
            return;
        }

        ImageRect r = SelectedZone.Model.Rect.ClampTo(_gray.Width, _gray.Height);
        if (r.IsEmpty)
        {
            Status = "区域不在图像内";
            return;
        }

        if (SelectedZone.Kind != EZoneKind.Graphic)
        {
            SelectedZone.Kind = EZoneKind.Graphic;
        }

        SelectedZone.SetRect(r);
        SelectedZone.SetReference(ImageOps.EncodeReference(_gray.Crop(r)));
        Status = $"已将当前图像的 {SelectedZone.Name} 采集为参考图（请确认当前是良品）";
    }

    private void SetAnchorFromSelection()
    {
        if (SelectedZone == null || _gray == null)
        {
            return;
        }

        ImageRect r = SelectedZone.Model.Rect.ClampTo(_gray.Width, _gray.Height);
        _recipe.Anchor.Enabled = true;
        _recipe.Anchor.Rect = r;
        _recipe.Anchor.Template = ImageOps.EncodeReference(_gray.Crop(r));
        _recipe.ImageWidth = _gray.Width;
        _recipe.ImageHeight = _gray.Height;
        MarkDirty();
        Raise(nameof(AnchorEnabled));
        Raise(nameof(AnchorText));
        Status = $"已把 {SelectedZone.Name} 的图案设为定位锚点（应选择每张标签都相同、纹理清晰的固定图案）";
    }

    private void ClearAnchor()
    {
        _recipe.Anchor = new AnchorSettings();
        MarkDirty();
        Raise(nameof(AnchorEnabled));
        Raise(nameof(AnchorText));
    }

    private void AddBinding()
    {
        var b = new FieldBinding { SourceKey = "PartNo", TargetZoneId = SelectedZone?.Id };
        _recipe.Bindings.Add(b);
        var vm = new BindingViewModel(b);
        Bindings.Add(vm);
        SelectedBinding = vm;
        MarkDirty();
    }

    private void RemoveBinding()
    {
        if (SelectedBinding == null)
        {
            return;
        }

        _recipe.Bindings.Remove(SelectedBinding.Model);
        Bindings.Remove(SelectedBinding);
        SelectedBinding = null;
        MarkDirty();
    }

    // ---------------- 文件 ----------------

    private async Task OpenImageAsync()
    {
        var dlg = new OpenFileDialog { Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*" };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        await LoadImageAsync(dlg.FileName);
    }

    public async Task LoadImageAsync(string path)
    {
        Status = "正在载入图像…";
        (BitmapSource bmp, GrayImage gray) = await Task.Run(() =>
        {
            BitmapSource b = WpfImageConverter.LoadBitmap(path);
            return (b, WpfImageConverter.ToGray(b));
        });
        _gray = gray;
        _imagePath = path;
        Image = bmp;
        ClearResults();
        if (_recipe.ImageWidth == 0 || _recipe.Zones.Count == 0)
        {
            _recipe.ImageWidth = gray.Width;
            _recipe.ImageHeight = gray.Height;
        }
        else if (_recipe.ImageWidth != gray.Width || _recipe.ImageHeight != gray.Height)
        {
            Warnings.Add($"图像 {gray.Width}x{gray.Height} 与配方 {_recipe.ImageWidth}x{_recipe.ImageHeight} 不一致，人工区域可能错位");
        }

        Status = $"{Path.GetFileName(path)}  {gray.Width}x{gray.Height}";
        FitRequested?.Invoke(this, EventArgs.Empty);
        CommandManager.InvalidateRequerySuggested();
    }

    private void NewRecipe()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        ApplyRecipe(new InspectionRecipe { ImageWidth = _gray?.Width ?? 0, ImageHeight = _gray?.Height ?? 0 }, null);
    }

    private void OpenRecipe()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        var dlg = new OpenFileDialog { Filter = "配方|*.json|所有文件|*.*" };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        try
        {
            ApplyRecipe(RecipeStore.Load(dlg.FileName), dlg.FileName);
            Status = "已载入配方 " + Path.GetFileName(dlg.FileName);
        }
        catch (Exception ex)
        {
            ShowError(new InvalidDataException("配方读取失败：" + ex.Message, ex));
        }
    }

    private void SaveRecipe(bool saveAs)
    {
        RecipeValidation v = RecipeValidator.Validate(_recipe);
        if (!v.IsValid && MessageBox.Show("配方存在错误，检测时会报错：\n" + string.Join("\n", v.Errors) + "\n\n仍然保存？", "配方校验", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        string? path = _recipePath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog { Filter = "配方|*.json", FileName = _recipe.Name + ".json" };
            if (dlg.ShowDialog() != true)
            {
                return;
            }

            path = dlg.FileName;
        }

        RecipeStore.Save(_recipe, path);
        _recipePath = path;
        _dirty = false;
        Raise(nameof(Title));
        Status = "配方已保存 " + path;
    }

    private void ApplyRecipe(InspectionRecipe recipe, string? path)
    {
        _recipe = recipe;
        _recipePath = path;
        Zones.Clear();
        Bindings.Clear();
        foreach (Zone z in recipe.Zones)
        {
            Attach(z);
        }

        foreach (FieldBinding b in recipe.Bindings)
        {
            Bindings.Add(new BindingViewModel(b));
        }

        SelectedZone = null;
        _dirty = false;
        ClearResults();
        Warnings.Clear();
        foreach (string w in RecipeValidator.Validate(recipe).Warnings)
        {
            Warnings.Add(w);
        }

        foreach (string p in new[] { nameof(Title), nameof(RecipeName), nameof(ZoningMode), nameof(ModeHint), nameof(AnchorEnabled), nameof(AnchorText), nameof(AnchorSearchRadius), nameof(MissingJobDataVerdict), nameof(UnmatchedObjectVerdict), nameof(StrayInkArea), nameof(AutoMinGrade), nameof(ZoneTimeoutMs), nameof(LabelModelText), nameof(DetectLabelRegion), nameof(DetectFadedCodes), nameof(DetectOrientation), nameof(Deskew), nameof(Denoise) })
        {
            Raise(p);
        }

        RefreshGradingView();
    }

    public bool ConfirmDiscard()
    {
        if (!_dirty)
        {
            return true;
        }

        return MessageBox.Show("当前配方有未保存的修改，放弃修改？", "标签检测", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    private void Browse(Action<string> set, string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter + "|所有文件|*.*" };
        if (dlg.ShowDialog() == true)
        {
            set(dlg.FileName);
        }
    }

    // ---------------- 模型 ----------------

    private async Task LoadModelsAsync()
    {
        string rec = RecModelPath.Trim();
        string dict = RecDictPath.Trim();
        string det = DetModelPath.Trim();
        IsBusy = true;
        Status = "正在加载模型…";
        try
        {
            (PpOcrRecognizer? r, PpOcrDetector? d) = await Task.Run(() =>
            {
                PpOcrRecognizer? newRec = string.IsNullOrEmpty(rec) ? null : new PpOcrRecognizer(rec, string.IsNullOrEmpty(dict) ? null : dict);
                PpOcrDetector? newDet = null;
                try
                {
                    newDet = string.IsNullOrEmpty(det) ? null : new PpOcrDetector(det);
                }
                catch
                {
                    newRec?.Dispose();
                    throw;
                }

                return (newRec, newDet);
            });
            // 旧会话在新会话可用后才释放，加载失败时保留旧模型继续工作。
            _recognizer?.Dispose();
            _detector?.Dispose();
            _recognizer = r;
            _detector = d;
            InvalidateInspector();
            Status = "模型加载完成";
        }
        finally
        {
            IsBusy = false;
            UpdateEngineStatus();
        }
    }

    private void UpdateEngineStatus()
    {
        string rec = _recognizer != null ? $"识别：{_recognizer.Name}（{_recognizer.ClassCount} 类）" : "识别：未加载（字符区域将报“引擎不可用”）";
        string det = _detector != null ? $"检测：{_detector.Name}" : "检测：未加载（自动分区使用形态学）";
        EngineStatus = $"{rec}\n{det}\n读码：ZXing.Net";
    }

    // ---------------- 下发数据 ----------------

    private void EnqueueJob()
    {
        try
        {
            string id = string.IsNullOrWhiteSpace(JobId) ? DateTime.Now.ToString("HHmmssfff") : JobId.Trim();
            _queue.Enqueue(JobData.Parse(id, JobText, DateTimeOffset.Now.AddHours(8)));
            JobId = "";
            RefreshQueue();
            Status = $"已下发 {id}，队列 {_queue.Count} 条";
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void RefreshQueue()
    {
        QueueItems.Clear();
        foreach (JobData j in _queue.Snapshot())
        {
            QueueItems.Add($"{j.JobId}: " + string.Join("; ", j.Fields.Select(kv => kv.Key + "=" + kv.Value)));
        }
    }

    private JobData? TakeJobData()
    {
        if (UseQueue)
        {
            JobData? j = _queue.TryDequeue(DateTimeOffset.Now, out List<JobData> expired);
            foreach (JobData e in expired)
            {
                Warnings.Add($"下发数据 {e.JobId} 已过期，被跳过");
            }

            RefreshQueue();
            return j;
        }

        if (string.IsNullOrWhiteSpace(JobText) || JobText.Split('\n').All(l => l.Trim().Length == 0 || l.TrimEnd().EndsWith("=")))
        {
            return null;
        }

        return JobData.Parse("manual-" + DateTime.Now.ToString("HHmmss"), JobText);
    }

    // ---------------- 检测 ----------------

    private async Task RunAsync()
    {
        if (_gray == null)
        {
            return;
        }

        JobData? job = TakeJobData();
        InspectionRecipe snapshot = RecipeStore.Deserialize(RecipeStore.Serialize(_recipe));
        IsBusy = true;
        _cts = new CancellationTokenSource();
        Status = "检测中…";
        try
        {
            InspectionReport report = await Inspector.InspectAsync(new InspectionRequest(_gray, snapshot, job), _cts.Token);
            ShowReport(report);
            TrySaveReport(report);
            string geometry = (report.Rotation != 0 ? $"  旋正 {report.Rotation}°" : "") + (report.Skew != 0 ? $"  纠偏 {report.Skew:+0.0;-0.0}°" : "");
            Status = $"检测完成：{VerdictToTextConverter.For(report.Verdict)}  {report.ElapsedMs:F0} ms{geometry}" + (job != null ? $"  数据 {job.JobId}" : "  （无下发数据）");
            TimingText = string.Join(Environment.NewLine, report.Timings.Select(t => $"{t.Key}: {t.Value:F0} ms"));
        }
        catch (OperationCanceledException)
        {
            Status = "已取消";
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private async Task AutoZoneAsync()
    {
        if (_gray == null)
        {
            return;
        }

        IsBusy = true;
        Status = "自动分区中…";
        try
        {
            GrayImage gray = _gray;
            InspectionRecipe recipe = _recipe;
            LabelInspector inspector = Inspector;
            AutoZoningResult result = await Task.Run(() => inspector.ProposeZones(gray, recipe));
            if (result.Zones.Count == 0)
            {
                Status = "未发现可分区的内容";
                return;
            }

            if (MessageBox.Show($"自动找到 {result.Zones.Count} 个对象（{string.Join("、", result.Zones.GroupBy(z => z.Kind).Select(g => g.Key.ToDisplay() + g.Count()))}）。\n\n转为人工区域后可逐个调整类型、参数与绑定。是否添加？", "自动分区", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var idMap = new Dictionary<string, string>();
            foreach (Zone z in result.Zones)
            {
                ZoneViewModel vm = AddZone(z.Rect, z.Kind);
                vm.Model.Options.Symbology = z.Options.Symbology;
                vm.Name = z.Kind.ToDisplay() + vm.Id.Substring(1);
                idMap[z.Id] = vm.Id;
            }

            foreach ((string t, string c) in result.HumanReadableLinks)
            {
                var b = new FieldBinding { Name = "人读文字校验", TargetZoneId = idMap[t], Source = EBindingSource.Zone, SourceKey = idMap[c], Match = EMatchMode.IgnoreWhitespace };
                _recipe.Bindings.Add(b);
                Bindings.Add(new BindingViewModel(b));
            }

            if (ZoningMode == EZoningMode.Auto)
            {
                ZoningMode = EZoningMode.Manual;
            }

            Status = $"已添加 {result.Zones.Count} 个区域";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task BatchAsync()
    {
        var dlg = new OpenFolderDialog { Title = "选择要批量检测的图像文件夹" };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        string[] files = Directory.EnumerateFiles(dlg.FolderName)
            .Where(f => new[] { ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
        {
            Status = "文件夹中没有图像";
            return;
        }

        InspectionRecipe snapshot = RecipeStore.Deserialize(RecipeStore.Serialize(_recipe));
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var counts = new Dictionary<EVerdict, int>();
        LabelInspector inspector = Inspector;
        string outDir = Path.Combine(dlg.FolderName, "reports-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        // 流水线：检测第 i 张时后台已在解码第 i+1 张；报告写盘也放后台，批量吞吐取决于检测本身。
        static Task<GrayImage> LoadAsync(string file)
        {
            return Task.Run(() => WpfImageConverter.ToGray(WpfImageConverter.LoadBitmap(file)));
        }

        var saves = new List<Task>();
        try
        {
            Task<GrayImage>? next = LoadAsync(files[0]);
            for (int i = 0; i < files.Length; i++)
            {
                _cts.Token.ThrowIfCancellationRequested();
                Status = $"批量 {i + 1}/{files.Length}: {Path.GetFileName(files[i])}";
                Task<GrayImage> current = next!;
                next = i + 1 < files.Length ? LoadAsync(files[i + 1]) : null;
                InspectionReport report;
                try
                {
                    GrayImage gray = await current;
                    JobData? job = UseQueue ? TakeJobData() : null;
                    report = await inspector.InspectAsync(new InspectionRequest(gray, snapshot, job), _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    report = new InspectionReport { RecipeName = snapshot.Name };
                    report.Findings.Add(new Finding("image_load_failed", EVerdict.Error, ex.Message));
                    report.ComputeVerdict();
                }

                counts[report.Verdict] = counts.GetValueOrDefault(report.Verdict) + 1;
                string target = Path.Combine(outDir, Path.GetFileNameWithoutExtension(files[i]) + ".json");
                saves.Add(Task.Run(() => RecipeStore.SaveReport(report, target)));
            }

            await Task.WhenAll(saves);
            Status = $"批量完成 {files.Length} 张：" + string.Join("  ", counts.OrderBy(k => k.Key).Select(k => VerdictToTextConverter.For(k.Key) + " " + k.Value)) + $"  报告：{outDir}";
        }
        catch (OperationCanceledException)
        {
            Status = "批量已取消";
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void ClearResults()
    {
        Report = null;
        Results.Clear();
        Overlays.Clear();
        SelectedMetrics.Clear();
        foreach (ZoneViewModel z in Zones)
        {
            z.ClearResult();
        }
    }

    private void ShowReport(InspectionReport report)
    {
        // 先在内存里组好所有行和标记，再整批替换：几百个区域时界面只重排一次。
        foreach (ZoneViewModel z in Zones)
        {
            z.ClearResult();
        }

        Report = report;
        var rows = new List<ResultRow>();
        var markers = new List<OverlayMarker>();
        var zoneById = Zones.ToDictionary(z => z.Id);
        foreach (ZoneResult zr in report.Zones)
        {
            string quality = zr.Quality == null ? "" : $"{zr.Quality.Letter} / {zr.Quality.Score:F0}";
            string msg = string.Join("；", zr.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => f.Message));
            rows.Add(new ResultRow
            {
                Category = zr.Origin == EZoneOrigin.Auto ? "自动区域" : "区域",
                Name = zr.Name,
                Kind = zr.Kind.ToDisplay(),
                Reading = zr.Recognition?.Text.Replace("\n", " ⏎ ") ?? "",
                Quality = quality,
                Verdict = zr.Verdict,
                Message = msg,
                ZoneId = zr.ZoneId,
                ElapsedMs = zr.ElapsedMs,
            });
            if (zoneById.TryGetValue(zr.ZoneId, out ZoneViewModel? vm))
            {
                vm.Verdict = zr.Verdict;
                vm.ResultText = $"{VerdictToTextConverter.For(zr.Verdict)} {quality} {zr.Recognition?.Text.Replace("\n", " ")}";
            }
            else
            {
                markers.Add(new OverlayMarker
                {
                    X = zr.Rect.X,
                    Y = zr.Rect.Y,
                    Width = zr.Rect.Width,
                    Height = zr.Rect.Height,
                    Stroke = VerdictToBrushConverter.For(zr.Verdict),
                    Dashed = true,
                    Label = $"{zr.Kind.ToDisplay()} {VerdictToTextConverter.For(zr.Verdict)} {quality} {zr.Recognition?.Text.Replace("\n", " ")}",
                });
            }

            foreach (Finding f in zr.Findings.Where(f => f.Rect.HasValue && f.Verdict >= EVerdict.Review && f.Rect.Value != zr.Rect))
            {
                markers.Add(FindingMarker(f));
            }
        }

        foreach (BindingResult b in report.Bindings)
        {
            rows.Add(new ResultRow
            {
                Category = "绑定",
                Name = b.BindingName,
                Kind = b.AutoAssigned ? "自动配对" : "",
                Reading = b.Actual ?? "",
                Expected = b.Expected ?? "",
                Quality = b.Similarity > 0 ? $"{b.Similarity:P0}" : "",
                Verdict = b.Verdict,
                Message = b.Message,
                ZoneId = b.ZoneId,
            });
        }

        foreach (Finding f in report.Findings)
        {
            rows.Add(new ResultRow { Category = "全局", Name = f.Code, Verdict = f.Verdict, Message = f.Message });
            if (f.Rect.HasValue)
            {
                markers.Add(FindingMarker(f));
            }
        }

        Results.ReplaceAll(rows);
        Overlays.ReplaceAll(markers);
        if (SelectedZone != null)
        {
            ShowMetricsFor(SelectedZone.Id);
        }
        else
        {
            SelectedMetrics.ReplaceAll(Array.Empty<MetricRow>());
        }
    }

    private static OverlayMarker FindingMarker(Finding f)
    {
        ImageRect r = f.Rect!.Value;
        return new OverlayMarker
        {
            X = r.X - 2,
            Y = r.Y - 2,
            Width = r.Width + 4,
            Height = r.Height + 4,
            Stroke = VerdictToBrushConverter.For(f.Verdict),
            Label = f.Message,
        };
    }

    private void ShowMetricsFor(string? zoneId)
    {
        ZoneResult? zr = _report?.Zones.FirstOrDefault(z => z.ZoneId == zoneId);
        if (zr?.Quality == null)
        {
            SelectedMetrics.ReplaceAll(Array.Empty<MetricRow>());
            return;
        }

        var metrics = new List<MetricRow>();
        metrics.Add(new MetricRow { Name = "综合", Value = $"{zr.Quality.Score:F0} 分", Grade = zr.Quality.Letter.ToString(), Note = zr.Quality.Method });
        foreach (QualityMetric m in zr.Quality.Metrics)
        {
            metrics.Add(new MetricRow
            {
                Name = m.Name,
                Value = m.Applicable ? $"{m.Value:0.###} {m.Unit}" : "不可测",
                Grade = !m.Applicable ? "N/A" : m.Informational ? "参考" : $"{m.Letter} ({m.Grade:F1})",
                Note = m.Note ?? "",
            });
        }

        SelectedMetrics.ReplaceAll(metrics);
    }

    /// <summary>报告自动存档放到后台线程（JSON 序列化 + 写盘可达几十毫秒，不占用界面线程）。</summary>
    private void TrySaveReport(InspectionReport report)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DP.LabelInspection.V2", "reports", DateTime.Now.ToString("yyyyMMdd"));
        string file = Path.Combine(dir, $"{DateTime.Now:HHmmss}-{report.Id}.json");
        System.Windows.Threading.Dispatcher ui = System.Windows.Application.Current.Dispatcher;
        _ = Task.Run(() =>
        {
            try
            {
                RecipeStore.SaveReport(report, file);
            }
            catch (Exception ex)
            {
                ui.BeginInvoke(() => Warnings.Add("报告自动保存失败：" + ex.Message));
            }
        });
    }

    private void ExportReport()
    {
        if (_report == null)
        {
            return;
        }

        var dlg = new SaveFileDialog { Filter = "报告|*.json", FileName = $"report-{_report.Id}.json" };
        if (dlg.ShowDialog() == true)
        {
            RecipeStore.SaveReport(_report, dlg.FileName);
            Status = "报告已导出 " + dlg.FileName;
        }
    }

    private void MarkDirty()
    {
        if (!_dirty)
        {
            _dirty = true;
            Raise(nameof(Title));
        }
    }

    public void ShowError(Exception ex)
    {
        Status = "错误：" + ex.Message;
        MessageBox.Show(ex.Message, "标签检测", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _recognizer?.Dispose();
        _detector?.Dispose();
    }
}
