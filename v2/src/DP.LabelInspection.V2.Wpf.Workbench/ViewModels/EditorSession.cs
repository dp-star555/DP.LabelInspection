using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Hosting;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;
using DP.LabelInspection.V2.Trends;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>编辑器的使用场景：独立软件（有文件菜单、批量）或流程节点配置页（配方由节点配置包管理）。</summary>
public enum EEditorMode
{
    App,
    Node,
}

/// <summary>
/// 检测编辑会话：当前图像、配方（草稿）、区域与绑定、检测运行与结果。工作台、字库制作、良品模型页和节点配置页共用同一会话。
/// 耗时操作全部在后台执行、可取消；异常只进状态栏/对话框，不让程序退出。检测使用配方快照，运行期间锁定编辑。
/// </summary>
public sealed partial class EditorSession : ObservableObject, IDisposable
{
    private readonly IWorkbenchHost _host;
    private readonly JobDataQueue _queue = new();
    private InspectionRecipe _recipe = new();
    private string? _recipePath;
    private GrayImage? _gray;
    private BitmapSource? _image;
    private string? _imagePath;
    private ZoneItem? _selectedZone;
    private BindingItem? _selectedBinding;
    private ResultRow? _selectedResult;
    private InspectionReport? _report;
    private string _status = "就绪";
    private bool _isBusy;
    private bool _dirty;
    private double _zoom = 1;
    private int _fitToken;
    private CancellationTokenSource? _cts;
    private LabelInspector? _inspector;
    private string _jobText = "PartNo=\nLot=\nSerial=";
    private string _jobId = "";
    private bool _useQueue;
    private string _timingTotal = "";
    private bool _showZones = true;
    private bool _showAuto = true;
    private bool _showDefects = true;
    private bool _showPaper;
    private bool _showImaging = true;
    private Option<EResultGroup?> _selectedFilter;
    private Option<EZoningMode> _selectedMode;
    private string _recPath;
    private string _dictPath;
    private string _detPath;
    private int _rightTab;

    public EditorSession(IWorkbenchHost host, EEditorMode mode = EEditorMode.App)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Mode = mode;
        Dialogs = host.Dialogs;
        Zones.CollectionChanged += (_, _) => Raise(nameof(ZoneIdsForBinding));

        Filters = new ObservableCollection<Option<EResultGroup?>>
        {
            new(null, "全部"),
            new(EResultGroup.Ng, "NG"),
            new(EResultGroup.Review, "复核"),
            new(EResultGroup.Imaging, "成像"),
            new(EResultGroup.Error, "错误"),
            new(EResultGroup.Trend, "趋势"),
            new(EResultGroup.Ok, "OK"),
        };
        _selectedFilter = Filters[0];
        ResultsView = CollectionViewSource.GetDefaultView(Results);
        ResultsView.Filter = o => _selectedFilter.Value == null || (o is ResultRow r && r.Group == _selectedFilter.Value);

        ModeOptions = new[]
        {
            new Option<EZoningMode>(EZoningMode.Manual, "人工"),
            new Option<EZoningMode>(EZoningMode.Auto, "自动"),
            new Option<EZoningMode>(EZoningMode.Hybrid, "混合"),
        };
        _selectedMode = ModeOptions[0];

        OpenImageCommand = new AsyncRelayCommand(OpenImageAsync, ShowError, () => !IsBusy);
        OpenRecipeCommand = new RelayCommand(OpenRecipe, () => !IsBusy);
        SaveRecipeCommand = new RelayCommand(() => SaveRecipe(false), () => !IsBusy);
        SaveRecipeAsCommand = new RelayCommand(() => SaveRecipe(true), () => !IsBusy);
        NewRecipeCommand = new RelayCommand(NewRecipe, () => !IsBusy);
        RunCommand = new AsyncRelayCommand(RunAsync, ShowError, () => !IsBusy && _gray != null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        AutoZoneCommand = new AsyncRelayCommand(AutoZoneAsync, ShowError, () => !IsBusy && _gray != null);
        CreateZoneCommand = new RelayCommand(p => CreateZone(p), _ => !IsBusy);
        DeleteZoneCommand = new RelayCommand(DeleteSelectedZone, () => !IsBusy && SelectedZone != null);
        DuplicateZoneCommand = new RelayCommand(DuplicateSelectedZone, () => !IsBusy && SelectedZone != null);
        CaptureReferenceCommand = new RelayCommand(CaptureReference, () => !IsBusy && SelectedZone != null && _gray != null);
        SetAnchorCommand = new RelayCommand(SetAnchorFromSelection, () => !IsBusy && SelectedZone != null && _gray != null);
        ClearAnchorCommand = new RelayCommand(ClearAnchor, () => !IsBusy && _recipe.Anchor.Enabled);
        AddBindingCommand = new RelayCommand(AddBinding, () => !IsBusy);
        RemoveBindingCommand = new RelayCommand(RemoveBinding, () => !IsBusy && SelectedBinding != null);
        EnqueueJobCommand = new RelayCommand(EnqueueJob);
        ClearQueueCommand = new RelayCommand(() =>
        {
            _queue.Clear();
            RefreshQueue();
        });
        ExportReportCommand = new RelayCommand(ExportReport, () => _report != null);
        BatchCommand = new AsyncRelayCommand(BatchAsync, ShowError, () => !IsBusy);
        ZoomInCommand = new RelayCommand(() => Zoom *= 1.25);
        ZoomOutCommand = new RelayCommand(() => Zoom /= 1.25);
        ZoomFitCommand = new RelayCommand(RequestFit);
        Zoom1Command = new RelayCommand(() => Zoom = 1);
        LoadModelsCommand = new AsyncRelayCommand(LoadModelsAsync, ShowError, () => !IsBusy);
        BrowseRecCommand = new RelayCommand(() => Browse(p => RecModelPath = p, "ONNX 模型|*.onnx"));
        BrowseDictCommand = new RelayCommand(() => Browse(p => RecDictPath = p, "字典|*.txt"));
        BrowseDetCommand = new RelayCommand(() => Browse(p => DetModelPath = p, "ONNX 模型|*.onnx"));
        NavigateCommand = new RelayCommand(p => NavigateRequested?.Invoke(this, p as string ?? ""));

        _recPath = host.ModelPaths.Recognizer;
        _dictPath = host.ModelPaths.Dictionary;
        _detPath = host.ModelPaths.Detector;
        InitializeExtensions();
        InitializeQuality();
        InitializeLayout();
    }

    // ---------------- 事件（供其他页面联动） ----------------

    /// <summary>配方整体被替换（新建/打开）。</summary>
    public event EventHandler? RecipeReplaced;

    /// <summary>当前图像变化。</summary>
    public event EventHandler? ImageChanged;

    /// <summary>检测结果变化。</summary>
    public event EventHandler? ReportChanged;

    /// <summary>请求宿主切换页面（参数：glyphs / training / node / workbench）。</summary>
    public event EventHandler<string>? NavigateRequested;

    public EEditorMode Mode { get; }

    public bool IsAppMode
    {
        get { return Mode == EEditorMode.App; }
    }

    public IDialogService Dialogs { get; }

    public IWorkbenchHost Host
    {
        get { return _host; }
    }

    // ---------------- 共享状态 ----------------

    /// <summary>当前配方（草稿）。其他页面直接修改后调用 <see cref="MarkDirty"/>。</summary>
    public InspectionRecipe Recipe
    {
        get { return _recipe; }
    }

    public GrayImage? Gray
    {
        get { return _gray; }
    }

    public string? ImagePath
    {
        get { return _imagePath; }
    }

    public InspectionReport? Report
    {
        get { return _report; }
        private set
        {
            Set(ref _report, value);
            RaiseMany(nameof(VerdictText), nameof(VerdictTone), nameof(VerdictDetail), nameof(HasReport));
            ReportChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool HasReport
    {
        get { return _report != null; }
    }

    /// <summary>
    /// 复用同一个检测器：它会记住现场摆放方向等自适应状态。引擎变化（加载模型、字库）时重建。
    /// </summary>
    public LabelInspector Inspector
    {
        get { return _inspector ??= new LabelInspector(_host.CreateEngines()); }
    }

    public void InvalidateInspector()
    {
        _inspector = null;
    }

    /// <summary>宿主在界面之外加载了模型（例如启动时自动加载）后调用：重建检测器、刷新引擎页的路径与状态。</summary>
    public void RefreshEngines()
    {
        _inspector = null;
        _recPath = _host.ModelPaths.Recognizer;
        _dictPath = _host.ModelPaths.Dictionary;
        _detPath = _host.ModelPaths.Detector;
        RaiseMany(nameof(EngineStatus), nameof(RecModelPath), nameof(RecDictPath), nameof(DetModelPath));
    }

    // ---------------- 集合 ----------------

    public ObservableCollection<ZoneItem> Zones { get; } = new();

    public ObservableCollection<BindingItem> Bindings { get; } = new();

    public BulkObservableCollection<ResultRow> Results { get; } = new();

    public ICollectionView ResultsView { get; }

    public BulkObservableCollection<OverlayItem> AutoOverlays { get; } = new();

    public BulkObservableCollection<OverlayItem> DefectOverlays { get; } = new();

    public BulkObservableCollection<OverlayItem> PaperOverlays { get; } = new();

    public BulkObservableCollection<OverlayItem> ImagingOverlays { get; } = new();

    public BulkObservableCollection<MetricItem> SelectedMetrics { get; } = new();

    public BulkObservableCollection<TimingSegment> Timings { get; } = new();

    public ObservableCollection<string> QueueItems { get; } = new();

    public ObservableCollection<string> Warnings { get; } = new();

    public ObservableCollection<Option<EResultGroup?>> Filters { get; }

    public IReadOnlyList<Option<EZoningMode>> ModeOptions { get; }

    public static EZoneKind[] ZoneKinds { get; } = Enum.GetValues<EZoneKind>();

    public static EGrade[] Grades { get; } = Enum.GetValues<EGrade>().Reverse().ToArray();

    public static EMatchMode[] MatchModes { get; } = Enum.GetValues<EMatchMode>();

    public static EBindingSource[] BindingSources { get; } = Enum.GetValues<EBindingSource>();

    public static EBarcodeSymbology[] Symbologies { get; } = Enum.GetValues<EBarcodeSymbology>();

    public static EVerdict[] Verdicts { get; } = Enum.GetValues<EVerdict>();

    public IEnumerable<string> ZoneIdsForBinding
    {
        get { return new[] { BindingItem.AutoTarget }.Concat(Zones.Select(z => z.Id)); }
    }

    // ---------------- 命令 ----------------

    public ICommand OpenImageCommand { get; }

    public ICommand OpenRecipeCommand { get; }

    public ICommand SaveRecipeCommand { get; }

    public ICommand SaveRecipeAsCommand { get; }

    public ICommand NewRecipeCommand { get; }

    public ICommand RunCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand AutoZoneCommand { get; }

    public ICommand CreateZoneCommand { get; }

    public ICommand DeleteZoneCommand { get; }

    public ICommand DuplicateZoneCommand { get; }

    public ICommand CaptureReferenceCommand { get; }

    public ICommand SetAnchorCommand { get; }

    public ICommand ClearAnchorCommand { get; }

    public ICommand AddBindingCommand { get; }

    public ICommand RemoveBindingCommand { get; }

    public ICommand EnqueueJobCommand { get; }

    public ICommand ClearQueueCommand { get; }

    public ICommand ExportReportCommand { get; }

    public ICommand BatchCommand { get; }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    public ICommand ZoomFitCommand { get; }

    public ICommand Zoom1Command { get; }

    public ICommand LoadModelsCommand { get; }

    public ICommand BrowseRecCommand { get; }

    public ICommand BrowseDictCommand { get; }

    public ICommand BrowseDetCommand { get; }

    /// <summary>参数：glyphs / training / node / workbench。</summary>
    public ICommand NavigateCommand { get; }

    // ---------------- 视窗 ----------------

    public BitmapSource? Image
    {
        get { return _image; }
        private set
        {
            Set(ref _image, value);
            RaiseMany(nameof(ImageWidth), nameof(ImageHeight), nameof(HasImage), nameof(ImageName));
        }
    }

    public bool HasImage
    {
        get { return _image != null; }
    }

    public string ImageName
    {
        get { return _imagePath == null ? "" : Path.GetFileName(_imagePath); }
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
        set { Set(ref _zoom, Math.Clamp(value, 0.02, 16)); }
    }

    /// <summary>每次变化让视窗适应窗口一次。</summary>
    public int FitToken
    {
        get { return _fitToken; }
        private set { Set(ref _fitToken, value); }
    }

    public void RequestFit()
    {
        FitToken++;
    }

    public bool ShowZones
    {
        get { return _showZones; }
        set { Set(ref _showZones, value); }
    }

    public bool ShowAuto
    {
        get { return _showAuto; }
        set { Set(ref _showAuto, value); }
    }

    public bool ShowDefects
    {
        get { return _showDefects; }
        set { Set(ref _showDefects, value); }
    }

    public bool ShowPaper
    {
        get { return _showPaper; }
        set { Set(ref _showPaper, value); }
    }

    public bool ShowImaging
    {
        get { return _showImaging; }
        set { Set(ref _showImaging, value); }
    }

    /// <summary>右侧页签索引（0 区域、1 数据绑定、2 设置、3 引擎）。</summary>
    public int RightTab
    {
        get { return _rightTab; }
        set { Set(ref _rightTab, value); }
    }

    // ---------------- 状态 ----------------

    public string Title
    {
        get { return $"{_recipe.Name}{(_dirty ? " *" : "")}"; }
    }

    public string RecipeFileText
    {
        get { return _recipePath != null ? Path.GetFileName(_recipePath) : "未保存"; }
    }

    public bool IsDirty
    {
        get { return _dirty; }
    }

    public string Status
    {
        get { return _status; }
        set { Set(ref _status, value); }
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

    public string VerdictText
    {
        get { return _report == null ? "—" : VerdictPresentation.ToText(_report.Verdict); }
    }

    public Tone VerdictTone
    {
        get { return VerdictPresentation.ToTone(_report?.Verdict); }
    }

    public string VerdictDetail
    {
        get
        {
            if (_report == null)
            {
                return _gray == null ? "尚未打开图像" : "尚未检测";
            }

            int ng = _report.Zones.Count(z => z.Verdict >= EVerdict.Fail) + _report.Bindings.Count(b => b.Verdict >= EVerdict.Fail);
            string geometry = (_report.Rotation != 0 ? $" · 旋正 {_report.Rotation}°" : "") + (_report.Skew != 0 ? $" · 纠偏 {_report.Skew:+0.0;-0.0}°" : "");
            // 识别与质量分开给出：质量差但读得出的标签一眼能看出来。
            string axes = $"识别 {VerdictPresentation.ToText(_report.ReadVerdict)} · 质量 {VerdictPresentation.ToText(_report.QualityVerdict)}"
                + (_report.ImagingVerdict >= EVerdict.Review ? " · 有成像问题" : "");
            return $"{axes}\n{_report.ElapsedMs:F0} ms · {_report.Zones.Count} 区域 · {ng} 项 NG{geometry}";
        }
    }

    public string TimingTotal
    {
        get { return _timingTotal; }
        private set { Set(ref _timingTotal, value); }
    }

    // ---------------- 配方字段 ----------------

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

    public Option<EZoningMode> SelectedMode
    {
        get { return _selectedMode; }
        set
        {
            if (value == null || !Set(ref _selectedMode, value))
            {
                return;
            }

            if (_recipe.ZoningMode != value.Value)
            {
                _recipe.ZoningMode = value.Value;
                MarkDirty();
            }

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
                EZoningMode.Auto => "自动分区：每张图自动找出码/文字/图形，下发字段按内容自动配对；忽略区仍生效。",
                _ => "混合：人工区按配置检测，其余位置自动分区补充，可发现区域外的多余内容/污点。",
            };
        }
    }

    public string AnchorText
    {
        get { return _recipe.Anchor.Enabled ? $"锚点 {_recipe.Anchor.Rect} · 搜索 ±{_recipe.Anchor.SearchRadius}px" : "未设置锚点（标签位置固定时可不设）"; }
    }

    public int AnchorSearchRadius
    {
        get { return _recipe.Anchor.SearchRadius; }
        set
        {
            _recipe.Anchor.SearchRadius = Math.Clamp(value, 1, 500);
            MarkDirty();
            RaiseMany(nameof(AnchorSearchRadius), nameof(AnchorText));
        }
    }

    public EVerdict MissingJobDataVerdict
    {
        get { return _recipe.Policy.MissingJobData; }
        set => EditRecipe(() => _recipe.Policy.MissingJobData = value);
    }

    public EVerdict PoorImageVerdict
    {
        get { return _recipe.Policy.PoorImage; }
        set => EditRecipe(() => _recipe.Policy.PoorImage = value);
    }

    public EVerdict UnmatchedObjectVerdict
    {
        get { return _recipe.AutoZoning.UnmatchedObjectVerdict; }
        set => EditRecipe(() => _recipe.AutoZoning.UnmatchedObjectVerdict = value);
    }

    public int StrayInkArea
    {
        get { return _recipe.AutoZoning.StrayInkArea; }
        set => EditRecipe(() => _recipe.AutoZoning.StrayInkArea = Math.Max(0, value));
    }

    public EGrade AutoMinGrade
    {
        get { return _recipe.AutoZoning.DefaultMinGrade; }
        set => EditRecipe(() => _recipe.AutoZoning.DefaultMinGrade = value);
    }

    public int ZoneTimeoutMs
    {
        get { return _recipe.Policy.ZoneTimeoutMs; }
        set => EditRecipe(() => _recipe.Policy.ZoneTimeoutMs = Math.Max(0, value));
    }

    public bool DetectLabelRegion
    {
        get { return _recipe.AutoZoning.DetectLabelRegion; }
        set => EditRecipe(() => _recipe.AutoZoning.DetectLabelRegion = value);
    }

    public bool DetectFadedCodes
    {
        get { return _recipe.AutoZoning.DetectFadedCodes; }
        set => EditRecipe(() => _recipe.AutoZoning.DetectFadedCodes = value);
    }

    public bool DetectOrientation
    {
        get { return _recipe.AutoZoning.DetectOrientation; }
        set => EditRecipe(() => _recipe.AutoZoning.DetectOrientation = value);
    }

    public bool Deskew
    {
        get { return _recipe.AutoZoning.Deskew; }
        set => EditRecipe(() => _recipe.AutoZoning.Deskew = value);
    }

    public bool Denoise
    {
        get { return _recipe.AutoZoning.Denoise; }
        set => EditRecipe(() => _recipe.AutoZoning.Denoise = value);
    }

    public string LabelModelText
    {
        get
        {
            Anomaly.AnomalyModel? m = _recipe.LabelModel;
            return m == null ? "未训练（可选）" : $"已训练：{m.SampleCount} 张良品 · {m.TrainedAt:yyyy-MM-dd HH:mm}";
        }
    }

    public string CalibrationText
    {
        get
        {
            Quality.ReflectanceCalibration c = _recipe.Grading.Calibration;
            return !c.Enabled ? "未标定（按纸面亮度归一化）" : c.IsValid ? $"已标定：灰度 {c.MeasuredDark:F0}→{c.ReferenceDark:F0}%，{c.MeasuredLight:F0}→{c.ReferenceLight:F0}%" : "标定无效";
        }
    }

    // ---------------- 选择 ----------------

    public ZoneItem? SelectedZone
    {
        get { return _selectedZone; }
        set
        {
            if (Set(ref _selectedZone, value))
            {
                ShowMetricsFor(value?.Id);
                Raise(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection
    {
        get { return _selectedZone != null; }
    }

    public BindingItem? SelectedBinding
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
                ZoneItem? z = Zones.FirstOrDefault(z => z.Id == value.ZoneId);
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

    public Option<EResultGroup?> SelectedFilter
    {
        get { return _selectedFilter; }
        set
        {
            if (value != null && Set(ref _selectedFilter, value))
            {
                ResultsView.Refresh();
            }
        }
    }

    // ---------------- 下发数据 / 引擎 ----------------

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

    public string RecModelPath
    {
        get { return _recPath; }
        set { Set(ref _recPath, value); }
    }

    public string RecDictPath
    {
        get { return _dictPath; }
        set { Set(ref _dictPath, value); }
    }

    public string DetModelPath
    {
        get { return _detPath; }
        set { Set(ref _detPath, value); }
    }

    public string EngineStatus
    {
        get { return _host.EngineStatus; }
    }

    public string GlyphDirectory
    {
        get { return _host.Glyphs.Directory; }
    }

    // ================= 操作 =================

    public void MarkDirty()
    {
        if (!_dirty)
        {
            _dirty = true;
            RaiseMany(nameof(Title), nameof(IsDirty));
        }
    }

    /// <summary>其他页面改了配方的整体字段（整标模型、标定、阈值）后调用，刷新摘要文字。</summary>
    public void NotifyRecipeEdited()
    {
        MarkDirty();
        RaiseMany(nameof(LabelModelText), nameof(CalibrationText));
    }

    private void EditRecipe(Action apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        apply();
        MarkDirty();
        Raise(name);
    }

    private void CreateZone(object? parameter)
    {
        if (parameter is Int32Rect r)
        {
            AddZone(new ImageRect(r.X, r.Y, r.Width, r.Height));
        }
    }

    public ZoneItem AddZone(ImageRect rect, EZoneKind kind = EZoneKind.Auto)
    {
        string id = NextZoneId();
        var zone = new Zone { Id = id, Name = "区域" + id.Substring(1), Rect = rect, Kind = kind };
        _recipe.Zones.Add(zone);
        ZoneItem vm = Attach(zone);
        SelectedZone = vm;
        RightTab = 0;
        MarkDirty();
        return vm;
    }

    private string NextZoneId()
    {
        int n = Zones.Count + 1;
        while (Zones.Any(z => z.Id == "z" + n))
        {
            n++;
        }

        return "z" + n;
    }

    private ZoneItem Attach(Zone zone)
    {
        var vm = new ZoneItem(zone);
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
        ZoneItem? z = SelectedZone;
        if (z == null)
        {
            return;
        }

        int bound = _recipe.Bindings.Count(b => b.TargetZoneId == z.Id || (b.Source == EBindingSource.Zone && b.SourceKey == z.Id));
        if (bound > 0 && !Dialogs.Confirm($"有 {bound} 条绑定引用该区域，删除区域将同时删除这些绑定。继续？", "删除区域"))
        {
            return;
        }

        foreach (BindingItem b in Bindings.Where(b => b.Model.TargetZoneId == z.Id || (b.Model.Source == EBindingSource.Zone && b.Model.SourceKey == z.Id)).ToList())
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
        ZoneItem? src = SelectedZone;
        if (src == null)
        {
            return;
        }

        Zone copy = src.Model.Clone();
        copy.Id = NextZoneId();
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

        SelectedZone.SetBounds(r.X, r.Y, r.Width, r.Height);
        SelectedZone.SetReference(ImageOps.EncodeReference(_gray.Crop(r)));
        Status = $"已将 {SelectedZone.Name} 采集为参考图（请确认当前是良品）";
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
        Raise(nameof(AnchorText));
        Status = $"已把 {SelectedZone.Name} 设为定位锚点（应选每张标签都相同、纹理清晰的固定图案）";
    }

    private void ClearAnchor()
    {
        _recipe.Anchor = new AnchorSettings();
        MarkDirty();
        Raise(nameof(AnchorText));
    }

    private void AddBinding()
    {
        var b = new FieldBinding { SourceKey = "PartNo", TargetZoneId = SelectedZone?.Id };
        _recipe.Bindings.Add(b);
        var vm = new BindingItem(b);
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
        string? path = Dialogs.PickImage("打开图像");
        if (path != null)
        {
            await LoadImageAsync(path);
        }
    }

    public async Task LoadImageAsync(string path)
    {
        Status = "正在载入图像…";
        (BitmapSource bmp, GrayImage raw, ColorImage? rawColor) = await Task.Run(() => BitmapIO.LoadImage(path));
        _rawBitmap = bmp;
        _rawGray = raw;
        _rawColor = rawColor;
        _imagePath = path;
        await ApplyGeometryAsync();
        GrayImage gray = _gray!;
        ClearResults();
        if (_recipe.ImageWidth == 0 || _recipe.Zones.Count == 0)
        {
            _recipe.ImageWidth = gray.Width;
            _recipe.ImageHeight = gray.Height;
        }
        else if (_recipe.ImageWidth != gray.Width || _recipe.ImageHeight != gray.Height)
        {
            Warnings.Add($"图像 {gray.Width}×{gray.Height} 与配方 {_recipe.ImageWidth}×{_recipe.ImageHeight} 不一致，人工区域可能错位");
        }

        Status = $"{Path.GetFileName(path)}  {gray.Width}×{gray.Height}";
        RequestFit();
        ImageChanged?.Invoke(this, EventArgs.Empty);
        CommandManager.InvalidateRequerySuggested();
    }

    private void NewRecipe()
    {
        if (ConfirmDiscard())
        {
            ApplyRecipe(new InspectionRecipe { ImageWidth = _gray?.Width ?? 0, ImageHeight = _gray?.Height ?? 0 }, null);
        }
    }

    private void OpenRecipe()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        string? path = Dialogs.PickOpen("配方|*.json|所有文件|*.*", "打开配方");
        if (path == null)
        {
            return;
        }

        try
        {
            ApplyRecipe(RecipeStore.Load(path), path);
            Status = "已载入配方 " + Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            ShowError(new InvalidDataException("配方读取失败：" + ex.Message, ex));
        }
    }

    private void SaveRecipe(bool saveAs)
    {
        RecipeValidation v = RecipeValidator.Validate(_recipe);
        if (!v.IsValid && !Dialogs.Confirm("配方存在错误，检测时会报错：\n" + string.Join("\n", v.Errors) + "\n\n仍然保存？", "配方校验"))
        {
            return;
        }

        string? path = _recipePath;
        if (saveAs || path == null)
        {
            path = Dialogs.PickSave("配方|*.json", _recipe.Name + ".json");
            if (path == null)
            {
                return;
            }
        }

        RecipeStore.Save(_recipe, path);
        _recipePath = path;
        _dirty = false;
        RaiseMany(nameof(Title), nameof(IsDirty), nameof(RecipeFileText));
        Status = "配方已保存 " + path;
    }

    /// <summary>替换整个配方（打开文件、节点配置页载入配置包时调用）。</summary>
    public void ApplyRecipe(InspectionRecipe recipe, string? path)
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
            Bindings.Add(new BindingItem(b));
        }

        SelectedZone = null;
        _dirty = false;
        _selectedMode = ModeOptions.First(m => m.Value == recipe.ZoningMode);
        ClearResults();
        Warnings.Clear();
        foreach (string w in RecipeValidator.Validate(recipe).Warnings)
        {
            Warnings.Add(w);
        }

        RaiseMany(nameof(Title), nameof(IsDirty), nameof(RecipeFileText), nameof(RecipeName), nameof(SelectedMode), nameof(ModeHint), nameof(AnchorText),
            nameof(AnchorSearchRadius), nameof(MissingJobDataVerdict), nameof(PoorImageVerdict), nameof(UnmatchedObjectVerdict), nameof(StrayInkArea),
            nameof(AutoMinGrade), nameof(ZoneTimeoutMs), nameof(DetectLabelRegion), nameof(DetectFadedCodes), nameof(DetectOrientation), nameof(Deskew),
            nameof(Denoise), nameof(LabelModelText), nameof(CalibrationText));
        OnRecipeApplied();
        RecipeReplaced?.Invoke(this, EventArgs.Empty);
    }

    public bool ConfirmDiscard()
    {
        return !_dirty || Dialogs.Confirm("当前配方有未保存的修改，放弃修改？", "标签检测");
    }

    private void Browse(Action<string> set, string filter)
    {
        string? p = Dialogs.PickOpen(filter + "|所有文件|*.*", "选择文件");
        if (p != null)
        {
            set(p);
        }
    }

    private async Task LoadModelsAsync()
    {
        IsBusy = true;
        Status = "正在加载模型…";
        try
        {
            await _host.LoadModelsAsync(new OcrModelPaths(RecModelPath.Trim(), RecDictPath.Trim(), DetModelPath.Trim()));
            InvalidateInspector();
            Status = "模型加载完成";
        }
        finally
        {
            IsBusy = false;
            Raise(nameof(EngineStatus));
        }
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

    /// <summary>按当前设置取一份下发数据（队列模式出队，手工模式解析文本框）。</summary>
    public JobData? TakeJobData()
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

        if (string.IsNullOrWhiteSpace(JobText) || JobText.Split('\n').All(l => l.Trim().Length == 0 || l.TrimEnd().EndsWith('=')))
        {
            return null;
        }

        return JobData.Parse("manual-" + DateTime.Now.ToString("HHmmss"), JobText);
    }

    // ---------------- 检测 ----------------

    /// <summary>配方快照（检测期间编辑不影响本次检测）。</summary>
    public InspectionRecipe SnapshotRecipe()
    {
        return RecipeStore.Deserialize(RecipeStore.Serialize(_recipe));
    }

    private async Task RunAsync()
    {
        if (_gray == null)
        {
            return;
        }

        JobData? job = TakeJobData();
        InspectionRecipe snapshot = SnapshotRecipe();
        IsBusy = true;
        _cts = new CancellationTokenSource();
        Status = "检测中…";
        try
        {
            InspectionReport report = await Inspector.InspectAsync(new InspectionRequest(_gray, snapshot, job) { Color = _color, AlreadyRectified = _rectified }, _cts.Token);
            ObserveTrend(report, snapshot);
            ShowReport(report);
            TrySaveReport(report);
            CaptureForReview(report, _rawGray ?? _gray, _rawColor, _imagePath, "工作台");
            Status = $"检测完成：{VerdictPresentation.ToText(report.Verdict)}  {report.ElapsedMs:F0} ms" + (job != null ? $"  数据 {job.JobId}" : "  （无下发数据）");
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

            string summary = string.Join("、", result.Zones.GroupBy(z => z.Kind).Select(g => g.Key.ToDisplay() + g.Count()));
            if (!Dialogs.Confirm($"自动找到 {result.Zones.Count} 个对象（{summary}）。\n\n转为人工区域后可逐个调整类型、参数与绑定。是否添加？", "自动分区"))
            {
                return;
            }

            var idMap = new Dictionary<string, string>();
            foreach (Zone z in result.Zones)
            {
                ZoneItem vm = AddZone(z.Rect, z.Kind);
                vm.Model.Options.Symbology = z.Options.Symbology;
                vm.Name = z.Kind.ToDisplay() + vm.Id.Substring(1);
                idMap[z.Id] = vm.Id;
            }

            foreach ((string t, string c) in result.HumanReadableLinks)
            {
                var b = new FieldBinding { Name = "人读文字校验", TargetZoneId = idMap[t], Source = EBindingSource.Zone, SourceKey = idMap[c], Match = EMatchMode.IgnoreWhitespace };
                _recipe.Bindings.Add(b);
                Bindings.Add(new BindingItem(b));
            }

            if (_recipe.ZoningMode == EZoningMode.Auto)
            {
                SelectedMode = ModeOptions.First(m => m.Value == EZoningMode.Manual);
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
        string? folder = Dialogs.PickFolder("选择要批量检测的图像文件夹");
        if (folder == null)
        {
            return;
        }

        string[] files = Directory.EnumerateFiles(folder)
            .Where(f => BitmapIO.ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
        {
            Status = "文件夹中没有图像";
            return;
        }

        InspectionRecipe snapshot = SnapshotRecipe();
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var counts = new Dictionary<EVerdict, int>();
        int newAlerts = 0;
        LabelInspector inspector = Inspector;
        string outDir = Path.Combine(folder, "reports-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        static Task<(GrayImage, ColorImage?)> LoadAsync(string file)
        {
            return Task.Run(() =>
            {
                BitmapSource b = BitmapIO.Load(file);
                return (BitmapIO.ToGray(b), BitmapIO.ToColor(b));
            });
        }

        var saves = new List<Task>();
        try
        {
            Task<(GrayImage, ColorImage?)>? next = LoadAsync(files[0]);
            for (int i = 0; i < files.Length; i++)
            {
                _cts.Token.ThrowIfCancellationRequested();
                Status = $"批量 {i + 1}/{files.Length}: {Path.GetFileName(files[i])}";
                Task<(GrayImage, ColorImage?)> current = next!;
                next = i + 1 < files.Length ? LoadAsync(files[i + 1]) : null;
                InspectionReport report;
                try
                {
                    (GrayImage gray, ColorImage? color) = await current;
                    JobData? job = UseQueue ? TakeJobData() : null;
                    report = await inspector.InspectAsync(new InspectionRequest(gray, snapshot, job) { Color = color }, _cts.Token);
                    ObserveTrend(report, snapshot);
                    newAlerts += report.TrendAlerts.Count(a => a.IsNew);
                    CaptureForReview(report, gray, color, files[i], "批量");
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
                InspectionReport toSave = report;
                saves.Add(Task.Run(() => RecipeStore.SaveReport(toSave, target)));
            }

            await Task.WhenAll(saves);
            Status = $"批量完成 {files.Length} 张：" + string.Join("  ", counts.OrderBy(k => k.Key).Select(k => VerdictPresentation.ToText(k.Key) + " " + k.Value))
                + (newAlerts > 0 ? $"  趋势预警 {newAlerts} 次" : "") + $"  报告：{outDir}";
            RaiseTrendStatus();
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
        Results.ReplaceAll(Array.Empty<ResultRow>());
        AutoOverlays.ReplaceAll(Array.Empty<OverlayItem>());
        DefectOverlays.ReplaceAll(Array.Empty<OverlayItem>());
        PaperOverlays.ReplaceAll(Array.Empty<OverlayItem>());
        ImagingOverlays.ReplaceAll(Array.Empty<OverlayItem>());
        CharOverlays.ReplaceAll(Array.Empty<OverlayItem>());
        SelectedMetrics.ReplaceAll(Array.Empty<MetricItem>());
        SelectedCharacters.ReplaceAll(Array.Empty<CharacterRow>());
        Timings.ReplaceAll(Array.Empty<TimingSegment>());
        TimingTotal = "";
        foreach (ZoneItem z in Zones)
        {
            z.ClearResult();
        }

        UpdateFilterCounts();
    }

    private static bool IsImagingCode(string code)
    {
        return FindingAspects.Of(code) == EFindingAspect.Imaging;
    }

    /// <summary>显示一份报告（主检测、节点试运行共用）。先在内存里组好所有行和标记，再整批替换。</summary>
    public void ShowReport(InspectionReport report)
    {
        foreach (ZoneItem z in Zones)
        {
            z.ClearResult();
        }

        Report = report;
        var rows = new List<ResultRow>();
        var auto = new List<OverlayItem>();
        var defects = new List<OverlayItem>();
        var imaging = new List<OverlayItem>();
        var zoneById = Zones.ToDictionary(z => z.Id);
        foreach (ZoneResult zr in report.Zones)
        {
            string quality = zr.Quality == null ? "" : $"{zr.Quality.Letter} / {zr.Quality.Score:F0}";
            string issues = string.Join("；", zr.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => $"[{f.Aspect.ToDisplay()}] {f.Message}"));
            string msg = zr.Verdict == EVerdict.Pass || string.IsNullOrEmpty(zr.Summary) ? issues : $"{zr.Summary}。{issues}";
            string reading = zr.Recognition?.Text.Replace("\n", " ⏎ ") ?? "";
            rows.Add(new ResultRow
            {
                Category = zr.Origin == EZoneOrigin.Auto ? "自动区域" : "区域",
                Name = zr.Name,
                Kind = zr.Kind.ToDisplay(),
                Reading = reading,
                ReadText = zr.ReadStatus.ToDisplay() + (zr.Recognition?.Margin is int margin ? $" · 余量{Inspection.RecognitionMargin.Letter(margin)}" : ""),
                Quality = quality,
                Verdict = zr.Verdict,
                Message = msg,
                ZoneId = zr.ZoneId,
                ElapsedMs = zr.ElapsedMs,
                IsImaging = zr.Verdict != EVerdict.Pass && zr.Findings.Where(f => f.Verdict == zr.Verdict).All(f => f.Aspect == EFindingAspect.Imaging),
            });
            if (zoneById.TryGetValue(zr.ZoneId, out ZoneItem? vm))
            {
                vm.Verdict = zr.Verdict;
                vm.Caption = $"{VerdictPresentation.ToText(zr.Verdict)} {quality} {zr.Recognition?.Text.Replace("\n", " ")}".Trim();
            }
            else
            {
                auto.Add(new OverlayItem
                {
                    X = zr.Rect.X,
                    Y = zr.Rect.Y,
                    Width = zr.Rect.Width,
                    Height = zr.Rect.Height,
                    Tone = VerdictPresentation.ToTone(zr.Verdict),
                    Dashed = true,
                    Label = $"{zr.Kind.ToDisplay()} {VerdictPresentation.ToText(zr.Verdict)} {quality} {zr.Recognition?.Text.Replace("\n", " ")}".Trim(),
                });
            }

            foreach (Finding f in zr.Findings.Where(f => f.Rect.HasValue && f.Verdict >= EVerdict.Review && f.Rect.Value != zr.Rect))
            {
                (IsImagingCode(f.Code) ? imaging : defects).Add(FindingMarker(f));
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
            rows.Add(new ResultRow { Category = "全局", Name = f.Code, Verdict = f.Verdict, Message = f.Message, IsImaging = IsImagingCode(f.Code) });
            if (f.Rect.HasValue)
            {
                (IsImagingCode(f.Code) ? imaging : defects).Add(FindingMarker(f));
            }
        }

        foreach (TrendAlert a in report.TrendAlerts)
        {
            rows.Add(new ResultRow
            {
                Category = "趋势",
                Name = a.ZoneName,
                Kind = a.MetricName,
                Verdict = EVerdict.Pass,
                IsTrend = true,
                Message = (a.IsNew ? "【新】" : "") + a,
                ZoneId = string.IsNullOrEmpty(a.ZoneId) ? null : a.ZoneId,
            });
        }

        CharOverlays.ReplaceAll(CharacterMarkers(report));

        var paper = new List<OverlayItem>();
        if (report.LabelRegion is ImageRect lr)
        {
            paper.Add(new OverlayItem { X = lr.X, Y = lr.Y, Width = lr.Width, Height = lr.Height, Tone = Tone.Neutral, Dashed = true, Label = report.PaperGray is double pg ? $"纸面 灰度 {pg:F0}" : "纸面" });
        }

        // NG 在前，OK 在后，便于一眼看到问题。
        rows = rows.OrderByDescending(r => r.Verdict).ThenByDescending(r => r.IsTrend).ThenBy(r => r.IsImaging).ToList();
        Results.ReplaceAll(rows);
        AutoOverlays.ReplaceAll(auto);
        DefectOverlays.ReplaceAll(defects);
        ImagingOverlays.ReplaceAll(imaging);
        PaperOverlays.ReplaceAll(paper);
        Timings.ReplaceAll(report.Timings.Select(t => new TimingSegment { Name = t.Key, Milliseconds = t.Value }));
        TimingTotal = $"共 {report.ElapsedMs:F0} ms";
        UpdateFilterCounts();
        ShowMetricsFor(SelectedZone?.Id);
    }

    private void UpdateFilterCounts()
    {
        foreach (Option<EResultGroup?> f in Filters)
        {
            string name = f.Value switch
            {
                null => "全部",
                EResultGroup.Ng => "NG",
                EResultGroup.Review => "复核",
                EResultGroup.Imaging => "成像",
                EResultGroup.Error => "错误",
                EResultGroup.Trend => "趋势",
                _ => "OK",
            };
            int n = f.Value == null ? Results.Count : Results.Count(r => r.Group == f.Value);
            f.Label = Results.Count == 0 ? name : $"{name} {n}";
        }

        ResultsView.Refresh();
    }

    internal static OverlayItem FindingMarker(Finding f)
    {
        ImageRect r = f.Rect!.Value;
        bool imaging = IsImagingCode(f.Code);
        return new OverlayItem
        {
            X = r.X - 2,
            Y = r.Y - 2,
            Width = r.Width + 4,
            Height = r.Height + 4,
            Tone = imaging ? Tone.Imaging : VerdictPresentation.ToTone(f.Verdict),
            Dashed = imaging,
            Filled = !imaging && f.Verdict >= EVerdict.Fail,
            Label = f.Message,
        };
    }

    private void ShowMetricsFor(string? zoneId)
    {
        ZoneResult? zr = _report?.Zones.FirstOrDefault(z => z.ZoneId == zoneId);
        ShowCharactersFor(zr);
        if (zr?.Quality == null)
        {
            SelectedMetrics.ReplaceAll(Array.Empty<MetricItem>());
            return;
        }

        var metrics = new List<MetricItem>
        {
            new() { Name = "综合", ValueText = $"{zr.Quality.Score:F0} 分", Grade = zr.Quality.Letter.ToString(), Fraction = zr.Quality.Grade / 4, Tone = VerdictPresentation.GradeTone(zr.Quality.Letter), Note = zr.Quality.Method },
        };
        foreach (QualityMetric m in zr.Quality.Metrics)
        {
            metrics.Add(new MetricItem
            {
                Name = m.Name,
                ValueText = m.Applicable ? $"{m.Value:0.###} {m.Unit}".Trim() : "不可测",
                Grade = !m.Applicable ? "N/A" : m.Informational ? "参考" : m.Letter.ToString(),
                Fraction = m.Applicable ? m.Grade / 4 : 0,
                Tone = !m.Applicable || m.Informational ? Tone.Neutral : VerdictPresentation.GradeTone(m.Letter),
                Note = m.Note ?? "",
            });
        }

        // 字符区的多维度分析：每个维度给出最差的字和平均等级（分析用，除已计入等级的参数外不影响判定）。
        foreach (DimensionSummary d in zr.Quality.Dimensions)
        {
            EGrade worst = GradeScale.ToLetter(d.WorstGrade);
            string who = d.WorstIndex is int i ? $"第 {i + 1} 字{(d.WorstChar != null ? $"“{d.WorstChar}”" : "")}" : "";
            metrics.Add(new MetricItem
            {
                Name = (d.Aspect == EFindingAspect.Recognition ? "识别·" : "维度·") + d.Name,
                ValueText = $"平均 {GradeScale.ToLetter(d.MeanGrade)}，最差 {who}",
                Grade = worst.ToString(),
                Fraction = d.WorstGrade / 4,
                Tone = VerdictPresentation.GradeTone(worst),
                Note = $"{d.Measured} 个字；{d.Note}",
            });
        }

        // 识别余量与第二识别方法：识别方面，和印刷质量分开显示。
        if (zr.Recognition?.Margin is int margin)
        {
            string letter = Inspection.RecognitionMargin.Letter(margin);
            EGrade g = Enum.TryParse(letter, out EGrade parsed) ? parsed : EGrade.F;
            metrics.Add(new MetricItem
            {
                Name = "识别·余量",
                ValueText = $"{margin}/4 级",
                Grade = letter,
                Fraction = margin / 4.0,
                Tone = VerdictPresentation.GradeTone(g),
                Note = zr.Recognition.MarginNote ?? "",
            });
        }

        if (zr.Recognition?.CrossCheck is string cross)
        {
            metrics.Add(new MetricItem { Name = "识别·交叉验证", ValueText = cross.Contains("不一致") ? "不一致" : "一致", Grade = "参考", Tone = Tone.Neutral, Note = cross });
        }

        SelectedMetrics.ReplaceAll(metrics);
    }

    /// <summary>报告自动存档放到后台线程，不占用界面线程。</summary>
    private void TrySaveReport(InspectionReport report)
    {
        string dir = Path.Combine(_host.ReportDirectory, DateTime.Now.ToString("yyyyMMdd"));
        string file = Path.Combine(dir, $"{DateTime.Now:HHmmss}-{report.Id}.json");
        System.Windows.Threading.Dispatcher ui = Application.Current.Dispatcher;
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

        string? path = Dialogs.PickSave("报告|*.json", $"report-{_report.Id}.json");
        if (path != null)
        {
            RecipeStore.SaveReport(_report, path);
            Status = "报告已导出 " + path;
        }
    }

    /// <summary>进入/退出忙碌状态（其他页面的长任务共用，避免与检测并发修改配方）。</summary>
    public IDisposable BeginBusy(string status)
    {
        IsBusy = true;
        Status = status;
        return new BusyScope(this);
    }

    private sealed class BusyScope : IDisposable
    {
        private EditorSession? _s;

        public BusyScope(EditorSession s)
        {
            _s = s;
        }

        public void Dispose()
        {
            if (_s != null)
            {
                _s.IsBusy = false;
                _s = null;
            }
        }
    }

    public void ShowError(Exception ex)
    {
        Status = "错误：" + ex.Message;
        Dialogs.ShowError(ex.Message);
    }

    public void Dispose()
    {
        _cts?.Cancel();
    }
}
