using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Geometry;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Review;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Wpf.Workbench.ViewModels;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Studio.Wizard;

/// <summary>区域的内容要求。</summary>
public enum EContentMode
{
    /// <summary>只检查印刷质量，不核对内容。</summary>
    None,

    /// <summary>内容固定（每张都一样，例如品名）。</summary>
    Fixed,

    /// <summary>内容由上位机/MES 每次下发（例如序列号）。</summary>
    JobField,
}

/// <summary>向导里的一个区域。</summary>
public sealed class WizardZone : ObservableObject
{
    private bool _keep = true;
    private EZoneKind _kind;
    private string _name;
    private string _reading = "";
    private Option<EContentMode> _content;
    private string _expected = "";
    private string _field = "";

    public WizardZone(Zone proposal, string name, Option<EContentMode>[] modes)
    {
        Proposal = proposal;
        _kind = proposal.Kind;
        _name = name;
        Modes = modes;
        _content = modes[0];
    }

    public Zone Proposal { get; }

    public Option<EContentMode>[] Modes { get; }

    public string Id { get; set; } = "";

    public bool Keep
    {
        get { return _keep; }
        set { Set(ref _keep, value); }
    }

    public EZoneKind Kind
    {
        get { return _kind; }
        set
        {
            if (Set(ref _kind, value))
            {
                Raise(nameof(HasContent));
            }
        }
    }

    public string Name
    {
        get { return _name; }
        set { Set(ref _name, value); }
    }

    public string RectText
    {
        get { return $"{Proposal.Rect.X},{Proposal.Rect.Y}  {Proposal.Rect.Width}×{Proposal.Rect.Height}"; }
    }

    /// <summary>码、文字才有“内容”。</summary>
    public bool HasContent
    {
        get { return _kind is EZoneKind.Text or EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix; }
    }

    public string Reading
    {
        get { return _reading; }
        set { Set(ref _reading, value); }
    }

    public Option<EContentMode> Content
    {
        get { return _content; }
        set
        {
            if (value != null && Set(ref _content, value))
            {
                RaiseMany(nameof(IsFixed), nameof(IsJob));
            }
        }
    }

    public bool IsFixed
    {
        get { return _content.Value == EContentMode.Fixed; }
    }

    public bool IsJob
    {
        get { return _content.Value == EContentMode.JobField; }
    }

    public string Expected
    {
        get { return _expected; }
        set { Set(ref _expected, value); }
    }

    public string Field
    {
        get { return _field; }
        set { Set(ref _field, value); }
    }

    /// <summary>与之配对的码（人读文字 = 码内容）。</summary>
    public WizardZone? LinkedCode { get; set; }

    public string LinkText
    {
        get { return LinkedCode == null ? "" : $"与 {LinkedCode.Name} 的内容一致"; }
    }

    public void RefreshLink()
    {
        Raise(nameof(LinkText));
    }
}

/// <summary>试运行一行。</summary>
public sealed class TrialRow
{
    public string Name { get; init; } = "";

    public string VerdictText { get; init; } = "";

    public Tone Tone { get; init; }

    public string Message { get; init; } = "";
}

/// <summary>
/// 建配方向导（只在独立软件里提供；做成节点后配方由外部下发）。
/// 步骤：样张 → 矫正 → 分区 → 内容 → 试运行 → 保存。每一步只问必要的问题，其余用默认值；
/// 完成后配方载入工作台，细节（评级、字库、颜色等）在工作台继续调。
/// </summary>
public sealed class RecipeWizardViewModel : ObservableObject
{
    public static readonly string[] StepTitles = { "样张", "矫正", "分区", "内容", "试运行", "保存" };

    private readonly EditorSession _session;
    private int _step;
    private string _imagePath = "";
    private GrayImage? _rawGray;
    private ColorImage? _rawColor;
    private BitmapSource? _rawBitmap;
    private GrayImage? _gray;
    private BitmapSource? _image;
    private int _fitToken;
    private bool _busy;
    private string _message = "";
    private Tone _messageTone = Tone.Neutral;
    private Option<ERectifyMode> _rectifyMode;
    private Option<ECylinderAxis> _axis;
    private double _radius;
    private string _name = "";
    private bool _trainModel;
    private AnomalyModel? _labelModel;
    private ImageRect _labelModelRect;
    private readonly List<string> _goods = new();
    private bool _zonesProposed;
    private List<(string Text, string Code)> _links = new();
    private string _trialSummary = "";

    public RecipeWizardViewModel(EditorSession session)
    {
        _session = session;
        RectifyModes = new[]
        {
            new Option<ERectifyMode>(ERectifyMode.None, "不矫正（正对拍摄的平整标签）"),
            new Option<ERectifyMode>(ERectifyMode.Perspective, "透视矫正（斜着拍）"),
            new Option<ERectifyMode>(ERectifyMode.Cylinder, "柱面展开（贴在瓶子、管子上）"),
        };
        _rectifyMode = RectifyModes[0];
        Axes = new[]
        {
            new Option<ECylinderAxis>(ECylinderAxis.Vertical, "竖直（瓶子竖放）"),
            new Option<ECylinderAxis>(ECylinderAxis.Horizontal, "水平（瓶子横放）"),
        };
        _axis = Axes[0];
        ContentModes = new[]
        {
            new Option<EContentMode>(EContentMode.None, "不核对内容"),
            new Option<EContentMode>(EContentMode.Fixed, "固定内容"),
            new Option<EContentMode>(EContentMode.JobField, "下发字段"),
        };

        PickImageCommand = new AsyncRelayCommand(PickImageAsync, OnError, () => !_busy);
        PreviewRectifyCommand = new AsyncRelayCommand(PreviewRectifyAsync, OnError, () => !_busy && _rawGray != null);
        ProposeCommand = new AsyncRelayCommand(ProposeAsync, OnError, () => !_busy && _gray != null);
        ReadCommand = new AsyncRelayCommand(ReadContentAsync, OnError, () => !_busy && Zones.Any(z => z.Keep));
        AddGoodsCommand = new RelayCommand(AddGoods, () => !_busy);
        ClearGoodsCommand = new RelayCommand(() =>
        {
            _goods.Clear();
            Raise(nameof(GoodsText));
        });
        TrialCommand = new AsyncRelayCommand(TrialAsync, OnError, () => !_busy && _gray != null);
        BackCommand = new RelayCommand(() => Step--, () => !_busy && _step > 0);
        NextCommand = new AsyncRelayCommand(NextAsync, OnError, () => !_busy && CanLeave(_step) && _step < StepTitles.Length - 1);
        FinishCommand = new AsyncRelayCommand(() => FinishAsync(save: true), OnError, () => !_busy && _gray != null && Zones.Any(z => z.Keep));
        FinishWithoutSaveCommand = new AsyncRelayCommand(() => FinishAsync(save: false), OnError, () => !_busy && _gray != null && Zones.Any(z => z.Keep));
        Message = "选一张良品图：同一版式、与生产同一相机和光源。";
    }

    /// <summary>完成后关闭窗口（true = 已载入工作台）。</summary>
    public event EventHandler<bool>? Completed;

    public Option<ERectifyMode>[] RectifyModes { get; }

    public Option<ECylinderAxis>[] Axes { get; }

    public Option<EContentMode>[] ContentModes { get; }

    public ObservableCollection<WizardZone> Zones { get; } = new();

    public BulkObservableCollection<OverlayItem> Overlays { get; } = new();

    public BulkObservableCollection<TrialRow> Trials { get; } = new();

    public IReadOnlyList<string> Steps
    {
        get { return StepTitles; }
    }

    public int Step
    {
        get { return _step; }
        set
        {
            int v = Math.Clamp(value, 0, StepTitles.Length - 1);
            if (Set(ref _step, v))
            {
                RaiseMany(nameof(IsStep0), nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4), nameof(IsStep5), nameof(IsLast), nameof(StepText));
                Message = StepHint(v);
                MessageTone = Tone.Neutral;
                UpdateOverlays();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsStep0 => _step == 0;

    public bool IsStep1 => _step == 1;

    public bool IsStep2 => _step == 2;

    public bool IsStep3 => _step == 3;

    public bool IsStep4 => _step == 4;

    public bool IsStep5 => _step == 5;

    public bool IsLast => _step == StepTitles.Length - 1;

    public string StepText
    {
        get { return $"第 {_step + 1} 步 / 共 {StepTitles.Length} 步 · {StepTitles[_step]}"; }
    }

    public BitmapSource? Image
    {
        get { return _image; }
        private set { Set(ref _image, value); }
    }

    public int FitToken
    {
        get { return _fitToken; }
        private set { Set(ref _fitToken, value); }
    }

    public bool IsBusy
    {
        get { return _busy; }
        private set
        {
            Set(ref _busy, value);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string Message
    {
        get { return _message; }
        private set { Set(ref _message, value); }
    }

    public Tone MessageTone
    {
        get { return _messageTone; }
        private set { Set(ref _messageTone, value); }
    }

    public string ImageText
    {
        get { return _rawGray == null ? "尚未选择" : $"{Path.GetFileName(_imagePath)} · {_rawGray.Width}×{_rawGray.Height}" + (_rawColor != null ? " · 彩色" : " · 灰度"); }
    }

    public Option<ERectifyMode> RectifyMode
    {
        get { return _rectifyMode; }
        set
        {
            if (value != null && Set(ref _rectifyMode, value))
            {
                Raise(nameof(IsCylinder));
                InvalidateGeometry();
            }
        }
    }

    public bool IsCylinder
    {
        get { return _rectifyMode.Value == ERectifyMode.Cylinder; }
    }

    public Option<ECylinderAxis> Axis
    {
        get { return _axis; }
        set
        {
            if (value != null && Set(ref _axis, value))
            {
                InvalidateGeometry();
            }
        }
    }

    public double Radius
    {
        get { return _radius; }
        set
        {
            if (Set(ref _radius, Math.Max(0, value)))
            {
                InvalidateGeometry();
            }
        }
    }

    public string Name
    {
        get { return _name; }
        set { Set(ref _name, value); }
    }

    public bool TrainModel
    {
        get { return _trainModel; }
        set { Set(ref _trainModel, value); }
    }

    public string GoodsText
    {
        get
        {
            return _goods.Count == 0
                ? "还没有加入其他良品。建议加 3～10 张不同批次的良品，检查配方会不会误判。"
                : $"另有 {_goods.Count} 张良品" + (_goods.Count + 1 >= AnomalyTrainer.MinSamples ? "" : $"（训练整标模型至少需要 {AnomalyTrainer.MinSamples} 张，含样张）");
        }
    }

    public string TrialSummary
    {
        get { return _trialSummary; }
        private set { Set(ref _trialSummary, value); }
    }

    public string SummaryText
    {
        get
        {
            int kept = Zones.Count(z => z.Keep);
            int fixedN = Zones.Count(z => z.Keep && z.HasContent && z.IsFixed);
            int job = Zones.Count(z => z.Keep && z.HasContent && z.IsJob);
            string geo = _rectifyMode.Value == ERectifyMode.None ? "不矫正" : _rectifyMode.Label;
            return $"{kept} 个区域（固定内容 {fixedN}，下发字段 {job}）· {geo}" + (_labelModel != null ? " · 含整标良品模型" : "");
        }
    }

    public ICommand PickImageCommand { get; }

    public ICommand PreviewRectifyCommand { get; }

    public ICommand ProposeCommand { get; }

    public ICommand ReadCommand { get; }

    public ICommand AddGoodsCommand { get; }

    public ICommand ClearGoodsCommand { get; }

    public ICommand TrialCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand NextCommand { get; }

    public ICommand FinishCommand { get; }

    public ICommand FinishWithoutSaveCommand { get; }

    // ---------------- 步骤 ----------------

    private static string StepHint(int step)
    {
        return step switch
        {
            0 => "选一张良品图：同一版式、与生产同一相机和光源。",
            1 => "正对拍摄的平整标签选“不矫正”。斜拍或贴在曲面上时选矫正方式，点“预览”确认标签被拉正。",
            2 => "点“自动分区”找出码、文字、图形。不需要的取消勾选，类型不对的直接改。",
            3 => "为码和文字选择内容要求：每张都一样的填“固定内容”，每次由上位机下发的填字段名。人读文字与码会自动配对核对。",
            4 => "加入几张其他良品试运行：良品应全部 OK。可顺便训练整标良品模型，用于发现污点、缺印等。",
            _ => "给配方起名并保存。完成后配方载入工作台，评级、字库、颜色等细节在工作台继续调。",
        };
    }

    private bool CanLeave(int step)
    {
        return step switch
        {
            0 => _rawGray != null,
            1 => _gray != null,
            2 => Zones.Any(z => z.Keep),
            _ => true,
        };
    }

    private async Task NextAsync()
    {
        if (_step == 1 && _gray == null)
        {
            await PreviewRectifyAsync();
            if (_gray == null)
            {
                return;
            }
        }

        Step++;
        if (_step == 2 && !_zonesProposed)
        {
            await ProposeAsync();
        }
        else if (_step == 3 && Zones.Any(z => z.Keep && z.HasContent && z.Reading.Length == 0))
        {
            await ReadContentAsync();
        }
        else if (_step == 5)
        {
            if (_name.Length == 0)
            {
                Name = Path.GetFileNameWithoutExtension(_imagePath);
            }

            Raise(nameof(SummaryText));
        }
    }

    // ---------------- 1 样张 ----------------

    private async Task PickImageAsync()
    {
        string? path = _session.Dialogs.PickImage("选择一张良品图");
        if (path == null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            (BitmapSource bmp, GrayImage gray, ColorImage? color) = await Task.Run(() => BitmapIO.LoadImage(path));
            _imagePath = path;
            _rawBitmap = bmp;
            _rawGray = gray;
            _rawColor = color;
            Zones.Clear();
            _zonesProposed = false;
            _labelModel = null;
            InvalidateGeometry();
            Image = bmp;
            FitToken++;
            Raise(nameof(ImageText));
            Message = LabelRegionFinder.Find(gray) == null
                ? "提示：没有找到明显的标签纸面（标签占满视野或与背景对比度低），矫正功能可能不可用。"
                : "已载入。下一步选择是否需要几何矫正。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- 2 矫正 ----------------

    private RectifySettings CurrentRectify()
    {
        return new RectifySettings
        {
            Mode = _rectifyMode.Value,
            Axis = _axis.Value,
            CylinderRadius = _radius,
        };
    }

    /// <summary>矫正设置变了：工作图作废，区域需要重新找。</summary>
    private void InvalidateGeometry()
    {
        _gray = null;
        if (_zonesProposed)
        {
            Zones.Clear();
            _zonesProposed = false;
        }

        if (_rawBitmap != null && _rectifyMode.Value == ERectifyMode.None)
        {
            _gray = _rawGray;
            Image = _rawBitmap;
        }

        UpdateOverlays();
        CommandManager.InvalidateRequerySuggested();
    }

    private RectifySettings? _fixedRectify;

    private async Task PreviewRectifyAsync()
    {
        if (_rawGray == null)
        {
            return;
        }

        RectifySettings s = CurrentRectify();
        if (s.Mode == ERectifyMode.None)
        {
            _gray = _rawGray;
            _fixedRectify = s;
            Image = _rawBitmap;
            FitToken++;
            return;
        }

        IsBusy = true;
        try
        {
            GrayImage raw = _rawGray;
            ColorImage? col = _rawColor;
            RectifyResult r = await Task.Run(() => Rectifier.Apply(raw, col, s));
            if (!r.Ok)
            {
                Message = "矫正失败：" + r.Message;
                MessageTone = Tone.Ng;
                return;
            }

            s.OutputWidth = r.Gray!.Width;
            s.OutputHeight = r.Gray.Height;
            _fixedRectify = s;
            _gray = r.Gray;
            Image = r.Color != null ? BitmapIO.ToBitmap(r.Color) : BitmapIO.ToBitmap(r.Gray);
            FitToken++;
            Message = $"矫正后 {r.Gray.Width}×{r.Gray.Height}（以后每张图都输出这个尺寸）。标签应已被拉正；不正时换方式或调整圆柱半径。";
            MessageTone = Tone.Ok;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- 3 分区 ----------------

    private InspectionRecipe BaseRecipe()
    {
        return new InspectionRecipe
        {
            Name = _name,
            ZoningMode = EZoningMode.Manual,
            ImageWidth = _gray?.Width ?? 0,
            ImageHeight = _gray?.Height ?? 0,
            Rectify = (_fixedRectify ?? new RectifySettings()).Clone(),
        };
    }

    private async Task ProposeAsync()
    {
        if (_gray == null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            GrayImage gray = _gray;
            var inspector = new LabelInspector(_session.Host.CreateEngines());
            InspectionRecipe recipe = BaseRecipe();
            AutoZoningResult result = await Task.Run(() => inspector.ProposeZones(gray, recipe));
            Zones.Clear();
            var byId = new Dictionary<string, WizardZone>();
            int n = 0;
            foreach (Zone z in result.Zones.OrderBy(z => z.Rect.Y / 20).ThenBy(z => z.Rect.X))
            {
                n++;
                var wz = new WizardZone(z, z.Kind.ToDisplay() + n, ContentModes);
                if (result.Readings.TryGetValue(z.Id, out BarcodeReading? reading))
                {
                    wz.Reading = reading.Text;
                }

                wz.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(WizardZone.Keep) or nameof(WizardZone.Kind))
                    {
                        UpdateOverlays();
                        CommandManager.InvalidateRequerySuggested();
                    }
                };
                Zones.Add(wz);
                byId[z.Id] = wz;
            }

            foreach ((string t, string c) in result.HumanReadableLinks)
            {
                if (byId.TryGetValue(t, out WizardZone? text) && byId.TryGetValue(c, out WizardZone? code))
                {
                    text.LinkedCode = code;
                }
            }

            _zonesProposed = true;
            UpdateOverlays();
            Message = Zones.Count == 0
                ? "没有找到内容。请确认图像是否拍到标签、对比度是否足够。"
                : $"找到 {Zones.Count} 个对象：" + string.Join("、", Zones.GroupBy(z => z.Kind).Select(g => g.Key.ToDisplay() + g.Count()));
            MessageTone = Zones.Count == 0 ? Tone.Review : Tone.Neutral;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateOverlays()
    {
        Overlays.ReplaceAll(Zones.Select(z => new OverlayItem
        {
            X = z.Proposal.Rect.X,
            Y = z.Proposal.Rect.Y,
            Width = z.Proposal.Rect.Width,
            Height = z.Proposal.Rect.Height,
            Tone = z.Keep ? Tone.Review : Tone.Neutral,
            Dashed = !z.Keep,
            Label = z.Keep ? z.Name : "",
        }));
    }

    // ---------------- 4 内容 ----------------

    /// <summary>按保留的区域构建配方。<paramref name="withContent"/> = false 时不加内容要求（读内容用）。</summary>
    private InspectionRecipe BuildRecipe(bool withContent)
    {
        InspectionRecipe r = BaseRecipe();
        int n = 0;
        foreach (WizardZone wz in Zones.Where(z => z.Keep))
        {
            wz.Id = "z" + ++n;
            var zone = new Zone { Id = wz.Id, Name = wz.Name, Rect = wz.Proposal.Rect, Kind = wz.Kind };
            zone.Options.Symbology = wz.Proposal.Options.Symbology;
            if (withContent && wz.HasContent && wz.IsFixed && wz.Expected.Length > 0)
            {
                zone.Content.Expected = wz.Expected;
            }

            r.Zones.Add(zone);
        }

        if (!withContent)
        {
            return r;
        }

        foreach (WizardZone wz in Zones.Where(z => z.Keep && z.HasContent))
        {
            if (wz.IsJob && wz.Field.Trim().Length > 0)
            {
                r.Bindings.Add(new FieldBinding { Name = wz.Field.Trim(), TargetZoneId = wz.Id, Source = EBindingSource.Job, SourceKey = wz.Field.Trim(), Match = EMatchMode.IgnoreWhitespace });
            }

            if (wz.LinkedCode is { Keep: true } code)
            {
                r.Bindings.Add(new FieldBinding { Name = "人读文字校验", TargetZoneId = wz.Id, Source = EBindingSource.Zone, SourceKey = code.Id, Match = EMatchMode.IgnoreWhitespace });
            }
        }

        if (_labelModel != null)
        {
            r.LabelModel = _labelModel;
            r.LabelModelRect = _labelModelRect;
        }

        return r;
    }

    /// <summary>在样张上读一遍码和文字，作为“固定内容”的默认值。</summary>
    private async Task ReadContentAsync()
    {
        if (_rawGray == null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            InspectionRecipe recipe = BuildRecipe(withContent: false);
            var inspector = new LabelInspector(_session.Host.CreateEngines());
            InspectionReport report = await inspector.InspectAsync(new InspectionRequest(_rawGray, recipe) { Color = _rawColor });
            var byId = report.Zones.ToDictionary(z => z.ZoneId);
            foreach (WizardZone wz in Zones.Where(z => z.Keep && z.HasContent))
            {
                if (byId.TryGetValue(wz.Id, out ZoneResult? zr) && zr.Recognition != null)
                {
                    wz.Reading = zr.Recognition.Text.Replace("\n", " ");
                    if (wz.Expected.Length == 0)
                    {
                        wz.Expected = zr.Recognition.Text;
                    }
                }
            }

            foreach (WizardZone wz in Zones)
            {
                wz.RefreshLink();
            }

            bool noOcr = Zones.Any(z => z.Keep && z.Kind == EZoneKind.Text && z.Reading.Length == 0);
            Message = noOcr
                ? "文字区没有读数：可能还没加载 OCR 模型。可以先选“不核对内容”或手填固定内容，之后在工作台补。"
                : StepHint(3);
            MessageTone = noOcr ? Tone.Review : Tone.Neutral;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- 5 试运行 ----------------

    private void AddGoods()
    {
        string[] files = _session.Dialogs.PickImages("选择其他良品图（同一版式）");
        _goods.AddRange(files.Where(f => !_goods.Contains(f) && f != _imagePath));
        Raise(nameof(GoodsText));
    }

    private async Task TrialAsync()
    {
        if (_rawGray == null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var files = new List<string> { _imagePath };
            files.AddRange(_goods);
            _labelModel = null;
            if (_trainModel)
            {
                if (files.Count < AnomalyTrainer.MinSamples)
                {
                    Message = $"训练整标良品模型至少需要 {AnomalyTrainer.MinSamples} 张良品（含样张）。";
                    MessageTone = Tone.Review;
                    return;
                }

                RectifySettings s = (_fixedRectify ?? new RectifySettings()).Clone();
                Message = $"训练整标良品模型（{files.Count} 张）…";
                (AnomalyModel m, ImageRect rect) = await Task.Run(() =>
                {
                    var grays = files.Select(f =>
                    {
                        GrayImage g = BitmapIO.LoadGray(f);
                        if (s.Mode == ERectifyMode.None)
                        {
                            return g;
                        }

                        RectifyResult r = Rectifier.Apply(g, null, s);
                        return r.Ok ? r.Gray! : throw new InvalidDataException(Path.GetFileName(f) + "：" + r.Message);
                    }).ToList();
                    return AnomalyTrainer.TrainLabel(grays);
                });
                _labelModel = m;
                _labelModelRect = rect;
            }

            InspectionRecipe recipe = BuildRecipe(withContent: true);
            var inspector = new LabelInspector(_session.Host.CreateEngines());
            var rows = new List<TrialRow>();
            int ok = 0;
            foreach (string f in files)
            {
                Message = $"试运行 {rows.Count + 1}/{files.Count}…";
                (_, GrayImage g, ColorImage? c) = await Task.Run(() => BitmapIO.LoadImage(f));
                InspectionReport report = await inspector.InspectAsync(new InspectionRequest(g, recipe) { Color = c });
                if (report.Verdict == EVerdict.Pass)
                {
                    ok++;
                }

                rows.Add(new TrialRow
                {
                    Name = Path.GetFileName(f),
                    VerdictText = VerdictPresentation.ToText(report.Verdict),
                    Tone = VerdictPresentation.ToTone(report.Verdict),
                    Message = string.Join("；", ReviewStore.ReasonsOf(report).Take(3).Select(x => $"{x.Zone} {x.Message}".Trim())),
                });
            }

            Trials.ReplaceAll(rows);
            bool jobBound = Zones.Any(z => z.Keep && z.HasContent && z.IsJob);
            TrialSummary = $"{files.Count} 张良品：{ok} 张 OK" + (jobBound ? "（绑定了下发字段的区域在没有下发数据时按配方的“缺少下发数据”处理）" : "");
            Message = ok == files.Count
                ? "良品全部通过。"
                : "有良品没通过：看原因，必要时回到上一步调整（取消某个区域、改内容要求），或完成后在工作台细调阈值。";
            MessageTone = ok == files.Count ? Tone.Ok : Tone.Review;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- 6 保存 ----------------

    private async Task FinishAsync(bool save)
    {
        if (!_session.ConfirmDiscard())
        {
            return;
        }

        InspectionRecipe recipe = BuildRecipe(withContent: true);
        recipe.Name = _name.Trim().Length > 0 ? _name.Trim() : Path.GetFileNameWithoutExtension(_imagePath);
        string? path = null;
        if (save)
        {
            path = _session.Dialogs.PickSave("配方|*.json", recipe.Name + ".json");
            if (path == null)
            {
                return;
            }

            RecipeStore.Save(recipe, path);
        }

        _session.ApplyRecipe(RecipeStore.Deserialize(RecipeStore.Serialize(recipe)), path);
        if (!save)
        {
            _session.MarkDirty();
        }

        await _session.LoadImageAsync(_imagePath);
        _session.Status = $"向导完成：{SummaryText}" + (path != null ? "，已保存 " + path : "（未保存）");
        Completed?.Invoke(this, true);
    }

    private void OnError(Exception ex)
    {
        IsBusy = false;
        Message = "出错：" + ex.Message;
        MessageTone = Tone.Error;
    }
}
