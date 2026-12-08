using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>标定用的一块区域（暗块 / 亮块），可在图上拖动、缩放。</summary>
public sealed class CalibrationPatch : ObservableObject, IEditableRegion
{
    private double _x;
    private double _y;
    private double _w;
    private double _h;
    private string _caption = "";
    private bool _selected;

    public CalibrationPatch(string label, Tone tone)
    {
        Label = label;
        Tone = tone;
    }

    public double X
    {
        get { return _x; }
    }

    public double Y
    {
        get { return _y; }
    }

    public double Width
    {
        get { return _w; }
    }

    public double Height
    {
        get { return _h; }
    }

    public string Label { get; }

    public string Caption
    {
        get { return _caption; }
        set { Set(ref _caption, value); }
    }

    public Tone Tone { get; }

    public bool IsSelected
    {
        get { return _selected; }
        set { Set(ref _selected, value); }
    }

    public ImageRect Rect
    {
        get { return new ImageRect((int)_x, (int)_y, (int)_w, (int)_h); }
    }

    public void SetBounds(int x, int y, int width, int height)
    {
        _x = x;
        _y = y;
        _w = Math.Max(4, width);
        _h = Math.Max(4, height);
        RaiseMany(nameof(X), nameof(Y), nameof(Width), nameof(Height));
    }
}

/// <summary>阈值影响预览一行：同一张图在旧阈值与新阈值下的判定。</summary>
public sealed record GradingPreviewRow(string Image, string Before, Tone BeforeTone, string After, Tone AfterTone, string Change);

/// <summary>
/// 良品模型 · 反射率标定 · 评级阈值。三者都改的是配方里的“参考”：良品统计模型（整标或单区）、灰度到反射率的映射、各指标的 A/B/C/D 分界。
/// 改动直接写入工作台当前配方（标记为未保存），检测时生效。
/// </summary>
public sealed class ReferenceTrainingViewModel : ObservableObject
{
    private const int LeaveOneOutLimit = 8;

    private readonly EditorSession _session;
    private readonly List<(string Name, GrayImage Image)> _goods = new();
    private int _tab;

    // 良品模型
    private Option<ZoneItem?>? _target;
    private SampleItem? _selectedGood;
    private string _trainMessage = "";
    private Tone _trainTone;
    private BitmapSource? _meanImage;
    private float[]? _stdValues;
    private int _mapWidth;
    private bool _showStd = true;
    private string _modelText = "";

    // 标定
    private GrayImage? _calGray;
    private BitmapSource? _calImage;
    private string _calImageName = "";
    private CalibrationPatch? _selectedPatch;
    private string _measureText = "把“暗块”“亮块”两个框拖到校准卡（或已知反射率的样块）上，再点“测量”。";
    private Tone _measureTone;

    // 评级
    private GradingProfile _baseline;
    private string _previewText = "选择若干张图，比较“基线阈值”和“当前阈值”下的判定差异。";
    private string _currentSource = "";

    public ReferenceTrainingViewModel(EditorSession session)
    {
        _session = session;
        _baseline = Clone(session.Recipe.Grading);

        AddGoodsCommand = new AsyncRelayCommand(AddGoodsAsync, _session.ShowError);
        UseCurrentGoodCommand = new RelayCommand(UseCurrentGood, () => _session.Gray != null);
        RemoveGoodCommand = new RelayCommand(RemoveGood, () => _selectedGood != null);
        ClearGoodsCommand = new RelayCommand(ClearGoods, () => _goods.Count > 0);
        TrainCommand = new AsyncRelayCommand(TrainAsync, _session.ShowError, () => _goods.Count >= AnomalyTrainer.MinSamples && !_session.IsBusy);
        SelfCheckCommand = new AsyncRelayCommand(() => SelfCheckAsync(false), _session.ShowError, () => CurrentModel != null && _goods.Count > 0 && !_session.IsBusy);
        ClearModelCommand = new RelayCommand(ClearModel, () => CurrentModel != null);

        LoadCalImageCommand = new RelayCommand(LoadCalImage);
        UseCurrentCalImageCommand = new RelayCommand(() => SetCalImage(_session.Gray, _session.ImageName), () => _session.Gray != null);
        MeasureCommand = new RelayCommand(Measure, () => _calGray != null);

        ResetThresholdsCommand = new RelayCommand(ResetThresholds);
        RefreshCurrentCommand = new RelayCommand(RefreshCurrentValues);
        SetBaselineCommand = new RelayCommand(() =>
        {
            _baseline = Clone(_session.Recipe.Grading);
            PreviewText = "已把当前阈值设为基线。";
        });
        PreviewCommand = new AsyncRelayCommand(PreviewAsync, _session.ShowError, () => !_session.IsBusy);

        DarkPatch = new CalibrationPatch("暗块", Tone.Accent);
        LightPatch = new CalibrationPatch("亮块", Tone.Review);
        Patches = new ObservableCollection<CalibrationPatch> { DarkPatch, LightPatch };

        ThresholdsView = CollectionViewSource.GetDefaultView(Thresholds);
        ThresholdsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ThresholdRow.Group)));

        _session.RecipeReplaced += (_, _) =>
        {
            _baseline = Clone(_session.Recipe.Grading);
            RebuildTargets();
            BuildThresholdRows();
            RaiseCalibration();
        };
        _session.Zones.CollectionChanged += (_, _) => RebuildTargets();
        _session.ReportChanged += (_, _) => RefreshCurrentValues();
        RebuildTargets();
        BuildThresholdRows();
    }

    public int Tab
    {
        get { return _tab; }
        set { Set(ref _tab, value); }
    }

    /// <summary>进入页面时调用：标定图默认用工作台当前图像，阈值“当前值”取最近一次检测。</summary>
    public void Activate()
    {
        RebuildTargets();
        if (_calGray == null && _session.Gray != null)
        {
            SetCalImage(_session.Gray, _session.ImageName);
        }

        RefreshCurrentValues();
        RaiseCalibration();
        ShowModel();
    }

    // =====================================================================
    // 良品模型
    // =====================================================================

    public ObservableCollection<Option<ZoneItem?>> Targets { get; } = new();

    public BulkObservableCollection<SampleItem> Goods { get; } = new();

    public ICommand AddGoodsCommand { get; }

    public ICommand UseCurrentGoodCommand { get; }

    public ICommand RemoveGoodCommand { get; }

    public ICommand ClearGoodsCommand { get; }

    public ICommand TrainCommand { get; }

    public ICommand SelfCheckCommand { get; }

    public ICommand ClearModelCommand { get; }

    public Option<ZoneItem?>? Target
    {
        get { return _target; }
        set
        {
            if (Set(ref _target, value))
            {
                ShowModel();
            }
        }
    }

    public bool IsWholeLabel
    {
        get { return _target?.Value == null; }
    }

    public SampleItem? SelectedGood
    {
        get { return _selectedGood; }
        set { Set(ref _selectedGood, value); }
    }

    public string GoodsText
    {
        get { return $"{_goods.Count} 张良品（至少 {AnomalyTrainer.MinSamples} 张；越多越能区分“正常波动”和缺陷，建议 10 张以上，覆盖不同批次）"; }
    }

    public string TrainMessage
    {
        get { return _trainMessage; }
        private set { Set(ref _trainMessage, value); }
    }

    public Tone TrainTone
    {
        get { return _trainTone; }
        private set { Set(ref _trainTone, value); }
    }

    public string ModelText
    {
        get { return _modelText; }
        private set { Set(ref _modelText, value); }
    }

    public BitmapSource? MeanImage
    {
        get { return _meanImage; }
        private set { Set(ref _meanImage, value); }
    }

    /// <summary>每像素灰度标准差（良品之间的波动），叠加为热度图：亮处 = 允许变化大（可变内容、纸边）。</summary>
    public float[]? StdValues
    {
        get { return _stdValues; }
        private set { Set(ref _stdValues, value); }
    }

    public int MapWidth
    {
        get { return _mapWidth; }
        private set { Set(ref _mapWidth, value); }
    }

    public bool ShowStd
    {
        get { return _showStd; }
        set { Set(ref _showStd, value); }
    }

    public bool HasModel
    {
        get { return CurrentModel != null; }
    }

    /// <summary>判定倍数 k：偏离超过 k·σ 才算异常。</summary>
    public double Sigma
    {
        get { return CurrentModel?.Sigma ?? 4; }
        set { EditModel(m => m.Sigma = Math.Clamp(Math.Round(value, 1), 1, 12)); }
    }

    /// <summary>最小灰度差：σ 很小（纸面）时也至少差这么多才算异常，压住噪声。</summary>
    public double MinDifference
    {
        get { return CurrentModel?.MinDifference ?? 40; }
        set { EditModel(m => m.MinDifference = (int)Math.Clamp(Math.Round(value), 5, 160)); }
    }

    /// <summary>允许的最大异常块面积（px）：超过判 NG。</summary>
    public double MaxDefectArea
    {
        get { return CurrentModel?.MaxDefectArea ?? 20; }
        set { EditModel(m => m.MaxDefectArea = (int)Math.Clamp(Math.Round(value), 1, 100000)); }
    }

    /// <summary>边缘容差（px）：在这个范围内的错位不算异常。</summary>
    public double EdgeTolerance
    {
        get { return CurrentModel?.EdgeTolerance ?? 1; }
        set { EditModel(m => m.EdgeTolerance = (int)Math.Clamp(Math.Round(value), 1, 4)); }
    }

    private AnomalyModel? CurrentModel
    {
        get { return _target?.Value is ZoneItem z ? z.Model.Options.AnomalyModel : _session.Recipe.LabelModel; }
    }

    private void RebuildTargets()
    {
        ZoneItem? keep = _target?.Value;
        bool hadTarget = _target != null;
        Targets.Clear();
        Targets.Add(new Option<ZoneItem?>(null, "整张标签"));
        foreach (ZoneItem z in _session.Zones.Where(z => z.Kind is not (EZoneKind.Ignore or EZoneKind.Auto)))
        {
            Targets.Add(new Option<ZoneItem?>(z, $"区域 · {z.Name}（{z.KindText}）"));
        }

        _target = (hadTarget && keep != null ? Targets.FirstOrDefault(t => t.Value == keep) : null) ?? Targets[0];
        Raise(nameof(Target));
        ShowModel();
    }

    private async Task AddGoodsAsync()
    {
        string[] files = _session.Dialogs.PickImages($"选择良品图（同一版式、同一相机，至少 {AnomalyTrainer.MinSamples} 张）");
        if (files.Length == 0)
        {
            return;
        }

        using (_session.BeginBusy($"读取 {files.Length} 张良品…"))
        {
            Func<string, GrayImage> load = _session.CreateRecipeLoader();
            List<(string, GrayImage)> loaded = await Task.Run(() => files.Select(f => (Path.GetFileName(f), load(f))).ToList());
            _goods.AddRange(loaded);
        }

        RefreshGoods();
    }

    private void UseCurrentGood()
    {
        if (_session.Gray != null && !_goods.Any(g => ReferenceEquals(g.Image, _session.Gray)))
        {
            _goods.Add((_session.ImageName.Length > 0 ? _session.ImageName : "当前图像", _session.Gray));
            RefreshGoods();
        }
    }

    private void RemoveGood()
    {
        if (_selectedGood?.Tag is int i && i >= 0 && i < _goods.Count)
        {
            _goods.RemoveAt(i);
            RefreshGoods();
        }
    }

    private void ClearGoods()
    {
        _goods.Clear();
        RefreshGoods();
    }

    private void RefreshGoods(IReadOnlyList<(string State, Tone Tone)>? states = null)
    {
        Goods.ReplaceAll(_goods.Select((g, i) => new SampleItem
        {
            Name = g.Name,
            Note = $"{g.Image.Width}×{g.Image.Height}",
            Thumbnail = BitmapIO.Thumbnail(g.Image, 120),
            State = states != null && i < states.Count ? states[i].State : "",
            Tone = states != null && i < states.Count ? states[i].Tone : Tone.Neutral,
            Tag = i,
        }).ToList());
        Raise(nameof(GoodsText));
    }

    /// <summary>
    /// 训练：整标用 <see cref="AnomalyTrainer.TrainLabel"/>（自动找纸面、大范围配准、按笔画宽定容差）；
    /// 单区用 <see cref="AnomalyTrainer.Train"/>，启用锚点时先按锚点修正每张图的区域位置。训练完自动做一次留一法自检。
    /// </summary>
    private async Task TrainAsync()
    {
        ZoneItem? zone = _target?.Value;
        var goods = _goods.ToList();
        InspectionRecipe recipe = _session.Recipe;
        using (_session.BeginBusy($"正在用 {goods.Count} 张良品训练{(zone == null ? "整标模型" : zone.Name)} …"))
        {
            if (zone == null)
            {
                (AnomalyModel model, ImageRect rect) = await Task.Run(() => AnomalyTrainer.TrainLabel(goods.Select(g => g.Image).ToList()));
                recipe.LabelModel = model;
                recipe.LabelModelRect = rect;
            }
            else
            {
                AnomalyModel? previous = zone.Model.Options.AnomalyModel;
                AnomalyModel model = await Task.Run(() => TrainZone(goods, zone.Model.Rect, recipe.Anchor));
                model.SearchRadius = 6;
                if (previous != null)
                {
                    model.Sigma = previous.Sigma;
                    model.MinDifference = previous.MinDifference;
                    model.MaxDefectArea = previous.MaxDefectArea;
                }

                zone.SetAnomalyModel(model);
            }

            _session.NotifyRecipeEdited();
            _session.InvalidateInspector();
        }

        ShowModel();
        await SelfCheckAsync(true);
    }

    private static AnomalyModel TrainZone(IReadOnlyList<(string Name, GrayImage Image)> goods, ImageRect zoneRect, AnchorSettings anchor)
    {
        GrayImage? anchorTemplate = anchor.Enabled && anchor.Template != null ? ImageOps.DecodeReference(anchor.Template) : null;
        var samples = new List<(GrayImage, ImageRect)>();
        foreach ((string name, GrayImage g) in goods)
        {
            ImageRect r = zoneRect;
            if (anchorTemplate != null)
            {
                MatchResult m = TemplateMatcher.Search(g, anchorTemplate, anchor.Rect.X, anchor.Rect.Y, anchor.SearchRadius);
                if (m.Score < anchor.MinScore)
                {
                    throw new InvalidOperationException($"{name} 锚点定位失败（相关度 {m.Score:F2}），不能作为良品样本");
                }

                r = r.Offset(m.X - anchor.Rect.X, m.Y - anchor.Rect.Y);
            }

            samples.Add((g, r));
        }

        return AnomalyTrainer.Train(samples, anchorTemplate != null ? 6 : 12);
    }

    /// <summary>
    /// 自检：每张良品都应判为通过。张数不多时用留一法（用其余良品训练、检这一张），更接近线上真实表现；
    /// 张数多时直接用已训练模型检测全部良品（偏乐观）。任何一张良品被判异常都说明参数过严或样张本身有问题。
    /// </summary>
    private async Task SelfCheckAsync(bool afterTraining)
    {
        AnomalyModel? model = CurrentModel;
        if (model == null || _goods.Count == 0)
        {
            return;
        }

        ZoneItem? zone = _target?.Value;
        var goods = _goods.ToList();
        InspectionRecipe recipe = _session.Recipe;
        GradingProfile grading = recipe.Grading;
        List<ImageRect> exclude = _session.Zones.Where(z => z.IsCode || recipe.Bindings.Any(b => b.TargetZoneId == z.Id)).Select(z => z.Model.Rect.Inflate(6, 6)).ToList();
        bool leaveOneOut = goods.Count > AnomalyTrainer.MinSamples && goods.Count <= LeaveOneOutLimit;
        List<(string, Tone, double)> results;
        using (_session.BeginBusy(leaveOneOut ? "留一法自检中…" : "自检中…"))
        {
            results = await Task.Run(() =>
            {
                var list = new List<(string, Tone, double)>();
                for (int i = 0; i < goods.Count; i++)
                {
                    AnomalyModel m = model;
                    ImageRect rect = zone?.Model.Rect ?? recipe.LabelModelRect;
                    if (leaveOneOut)
                    {
                        var others = goods.Where((_, k) => k != i).ToList();
                        if (zone == null)
                        {
                            (m, rect) = AnomalyTrainer.TrainLabel(others.Select(g => g.Image).ToList());
                        }
                        else
                        {
                            m = TrainZone(others, zone.Model.Rect, recipe.Anchor);
                            m.SearchRadius = model.SearchRadius;
                        }

                        m.Sigma = model.Sigma;
                        m.MinDifference = model.MinDifference;
                        m.MaxDefectArea = model.MaxDefectArea;
                        m.EdgeTolerance = model.EdgeTolerance;
                    }

                    var findings = new List<Finding>();
                    QualityMetric metric = new AnomalyDetector(grading).Detect(goods[i].Image, rect, m, findings, null, zone == null ? exclude : null);
                    bool fail = findings.Any(f => f.Verdict is EVerdict.Fail or EVerdict.Error);
                    list.Add((fail ? $"异常 {metric.Value:F0}px" : $"通过 {metric.Value:F0}px", fail ? Tone.Ng : Tone.Ok, metric.Value));
                }

                return list;
            });
        }

        RefreshGoods(results.Select(r => (r.Item1, r.Item2)).ToList());
        int bad = results.Count(r => r.Item2 == Tone.Ng);
        double worst = results.Count > 0 ? results.Max(r => r.Item3) : 0;
        string how = leaveOneOut ? "留一法自检" : "自检（用全部良品训练的模型，偏乐观）";
        string head = afterTraining ? $"已训练（{model.SampleCount} 张）。" : "";
        if (bad == 0)
        {
            TrainMessage = $"{head}{how}：{results.Count} 张良品全部通过，最大异常块 {worst:F0}px / 允许 {model.MaxDefectArea}px。";
            TrainTone = Tone.Ok;
        }
        else
        {
            TrainMessage = $"{head}{how}：{bad}/{results.Count} 张良品被判异常（最大 {worst:F0}px，允许 {model.MaxDefectArea}px）。先检查这些样张是否真是良品；确认是良品则加更多样张，或调大允许面积 / 判定倍数。";
            TrainTone = Tone.Review;
        }
    }

    private void ClearModel()
    {
        if (_target?.Value is ZoneItem z)
        {
            z.SetAnomalyModel(null);
        }
        else
        {
            _session.Recipe.LabelModel = null;
            _session.Recipe.LabelModelRect = default;
        }

        _session.NotifyRecipeEdited();
        _session.InvalidateInspector();
        TrainMessage = "已清除模型。";
        TrainTone = Tone.Neutral;
        RefreshGoods();
        ShowModel();
    }

    private void EditModel(Action<AnomalyModel> apply)
    {
        if (CurrentModel is AnomalyModel m)
        {
            apply(m);
            _session.NotifyRecipeEdited();
            _session.InvalidateInspector();
            RaiseMany(nameof(Sigma), nameof(MinDifference), nameof(MaxDefectArea), nameof(EdgeTolerance));
            ShowModelText(m);
        }
    }

    private void ShowModel()
    {
        AnomalyModel? m = CurrentModel;
        RaiseMany(nameof(HasModel), nameof(IsWholeLabel), nameof(Sigma), nameof(MinDifference), nameof(MaxDefectArea), nameof(EdgeTolerance));
        if (m == null || !m.IsValid)
        {
            MeanImage = null;
            StdValues = null;
            ModelText = IsWholeLabel
                ? "未训练。整标模型用多张良品统计每个像素的正常波动，可检出断笔、污渍、墨点、漏印等无需逐区设置的缺陷；码和绑定内容自动排除。"
                : "该区域未训练。区域模型只比对这一块，适合 Logo、固定文字等。";
            return;
        }

        byte[] mean = m.DecodeMean();
        byte[] std = m.DecodeStdDev();
        MeanImage = BitmapIO.ToBitmap(new GrayImage(m.Width, m.Height, mean));
        MapWidth = m.Width;
        StdValues = std.Select(v => (float)v).ToArray();
        ShowModelText(m);
    }

    private void ShowModelText(AnomalyModel m)
    {
        string where = IsWholeLabel ? $"比对区域 {_session.Recipe.LabelModelRect}" : $"{m.Width}×{m.Height}";
        ModelText = $"{m.SampleCount} 张良品 · {where} · 笔画约 {m.StrokeWidth:F1}px · 训练于 {m.TrainedAt:yyyy-MM-dd HH:mm}";
    }

    // =====================================================================
    // 反射率标定
    // =====================================================================

    public ObservableCollection<CalibrationPatch> Patches { get; }

    public CalibrationPatch DarkPatch { get; }

    public CalibrationPatch LightPatch { get; }

    public ICommand LoadCalImageCommand { get; }

    public ICommand UseCurrentCalImageCommand { get; }

    public ICommand MeasureCommand { get; }

    public BitmapSource? CalImage
    {
        get { return _calImage; }
        private set { Set(ref _calImage, value); }
    }

    public string CalImageName
    {
        get { return _calImageName; }
        private set { Set(ref _calImageName, value); }
    }

    public double CalImageWidth
    {
        get { return _calGray?.Width ?? 0; }
    }

    public double CalImageHeight
    {
        get { return _calGray?.Height ?? 0; }
    }

    public CalibrationPatch? SelectedPatch
    {
        get { return _selectedPatch; }
        set { Set(ref _selectedPatch, value); }
    }

    public string MeasureText
    {
        get { return _measureText; }
        private set { Set(ref _measureText, value); }
    }

    public Tone MeasureTone
    {
        get { return _measureTone; }
        private set { Set(ref _measureTone, value); }
    }

    public bool CalibrationEnabled
    {
        get { return Cal.Enabled; }
        set { EditCalibration(c => c.Enabled = value); }
    }

    public double MeasuredDark
    {
        get { return Cal.MeasuredDark; }
        set { EditCalibration(c => c.MeasuredDark = Math.Clamp(value, 0, 255)); }
    }

    public double MeasuredLight
    {
        get { return Cal.MeasuredLight; }
        set { EditCalibration(c => c.MeasuredLight = Math.Clamp(value, 0, 255)); }
    }

    public double ReferenceDark
    {
        get { return Cal.ReferenceDark; }
        set { EditCalibration(c => c.ReferenceDark = Math.Clamp(value, 0, 100)); }
    }

    public double ReferenceLight
    {
        get { return Cal.ReferenceLight; }
        set { EditCalibration(c => c.ReferenceLight = Math.Clamp(value, 0, 100)); }
    }

    public string CalibrationText
    {
        get
        {
            if (!Cal.Enabled)
            {
                return "未启用：反射率按纸面亮度归一化（纸面视为标称纸面反射率）。";
            }

            return Cal.IsValid
                ? $"已启用：灰度 {Cal.MeasuredDark:F0} → {Cal.ReferenceDark:F1}%，灰度 {Cal.MeasuredLight:F0} → {Cal.ReferenceLight:F1}%（线性）"
                : "标定无效（亮暗实测灰度差需 ≥ 10，且亮块标称值大于暗块），检测时按未标定处理。";
        }
    }

    /// <summary>几个灰度值映射成的反射率，便于核对。</summary>
    public string MappingText
    {
        get
        {
            if (!Cal.Enabled || !Cal.IsValid)
            {
                return "";
            }

            return string.Join("    ", new[] { 0, 64, 128, 192, 255 }.Select(g => $"{g} → {Cal.Map(g):F1}%"));
        }
    }

    private ReflectanceCalibration Cal
    {
        get { return _session.Recipe.Grading.Calibration; }
    }

    private void LoadCalImage()
    {
        string? path = _session.Dialogs.PickImage("选择校准卡图像（与生产同一相机、同一光源）");
        if (path != null)
        {
            SetCalImage(BitmapIO.LoadGray(path), Path.GetFileName(path));
        }
    }

    private void SetCalImage(GrayImage? gray, string name)
    {
        if (gray == null)
        {
            return;
        }

        bool sizeChanged = _calGray == null || _calGray.Width != gray.Width || _calGray.Height != gray.Height;
        _calGray = gray;
        CalImage = BitmapIO.ToBitmap(gray);
        CalImageName = name;
        RaiseMany(nameof(CalImageWidth), nameof(CalImageHeight));
        if (sizeChanged)
        {
            int s = Math.Max(16, Math.Min(gray.Width, gray.Height) / 8);
            DarkPatch.SetBounds(gray.Width / 3 - s / 2, gray.Height / 2 - s / 2, s, s);
            LightPatch.SetBounds(gray.Width * 2 / 3 - s / 2, gray.Height / 2 - s / 2, s, s);
        }
    }

    /// <summary>测量两个框的平均灰度（并报告均匀性：标准差大说明框到了边界外或光照不均）。</summary>
    private void Measure()
    {
        if (_calGray == null)
        {
            return;
        }

        (double darkMean, double darkStd)? d = Stats(DarkPatch.Rect);
        (double lightMean, double lightStd)? l = Stats(LightPatch.Rect);
        if (d == null || l == null)
        {
            MeasureText = "框不在图像内。";
            MeasureTone = Tone.Error;
            return;
        }

        DarkPatch.Caption = $"{d.Value.Item1:F1} ± {d.Value.Item2:F1}";
        LightPatch.Caption = $"{l.Value.Item1:F1} ± {l.Value.Item2:F1}";
        if (l.Value.Item1 - d.Value.Item1 < 10)
        {
            MeasureText = $"亮块（{l.Value.Item1:F0}）与暗块（{d.Value.Item1:F0}）灰度差不足 10，请检查两个框的位置。";
            MeasureTone = Tone.Review;
            return;
        }

        EditCalibration(c =>
        {
            c.MeasuredDark = Math.Round(d.Value.Item1, 1);
            c.MeasuredLight = Math.Round(l.Value.Item1, 1);
            c.Enabled = true;
        });
        bool uneven = d.Value.Item2 > 6 || l.Value.Item2 > 6;
        MeasureText = uneven
            ? "已测量并启用标定。注意：框内灰度不均匀（标准差 > 6），框可能压到了色块边界，或光照不均。"
            : "已测量并启用标定。请确认暗块 / 亮块的标称反射率（校准卡上印的值）。";
        MeasureTone = uneven ? Tone.Review : Tone.Ok;
    }

    private (double, double)? Stats(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(_calGray!.Width, _calGray.Height);
        if (r.Width < 2 || r.Height < 2)
        {
            return null;
        }

        byte[] px = _calGray.Crop(r).Pixels;
        double mean = px.Average(v => (double)v);
        double var = px.Average(v => (v - mean) * (v - mean));
        return (mean, Math.Sqrt(var));
    }

    private void EditCalibration(Action<ReflectanceCalibration> apply)
    {
        apply(Cal);
        _session.NotifyRecipeEdited();
        RaiseCalibration();
    }

    private void RaiseCalibration()
    {
        RaiseMany(nameof(CalibrationEnabled), nameof(MeasuredDark), nameof(MeasuredLight), nameof(ReferenceDark), nameof(ReferenceLight), nameof(CalibrationText), nameof(MappingText), nameof(MinEdgeContrast));
    }

    // =====================================================================
    // 评级阈值
    // =====================================================================

    public ObservableCollection<ThresholdRow> Thresholds { get; } = new();

    public ICollectionView ThresholdsView { get; }

    public BulkObservableCollection<GradingPreviewRow> PreviewRows { get; } = new();

    public ICommand ResetThresholdsCommand { get; }

    public ICommand RefreshCurrentCommand { get; }

    public ICommand SetBaselineCommand { get; }

    public ICommand PreviewCommand { get; }

    public double MinEdgeContrast
    {
        get { return _session.Recipe.Grading.MinEdgeContrast; }
        set
        {
            _session.Recipe.Grading.MinEdgeContrast = Math.Clamp(value, 0, 100);
            _session.NotifyRecipeEdited();
            Raise();
        }
    }

    public string PreviewText
    {
        get { return _previewText; }
        private set { Set(ref _previewText, value); }
    }

    public string CurrentSource
    {
        get { return _currentSource; }
        private set { Set(ref _currentSource, value); }
    }

    private void BuildThresholdRows()
    {
        GradingProfile Profile() => _session.Recipe.Grading;
        EZoneKind[] linear = { EZoneKind.Barcode1D };
        EZoneKind[] matrix = { EZoneKind.QrCode, EZoneKind.DataMatrix };
        EZoneKind[] codes = { EZoneKind.Barcode1D, EZoneKind.QrCode, EZoneKind.DataMatrix };
        EZoneKind[] text = { EZoneKind.Text };
        EZoneKind[] graphic = { EZoneKind.Graphic };
        Thresholds.Clear();
        void Add(string group, string name, string key, EZoneKind[] kinds, Func<GradingProfile, GradeThresholds> get, Action<GradingProfile, GradeThresholds> set)
        {
            Thresholds.Add(new ThresholdRow(group, name, key, kinds, () => get(Profile()), v => set(Profile(), v), () =>
            {
                _session.NotifyRecipeEdited();
            }));
        }

        Add("码", "符号反差 SC(%)", "symbol_contrast", codes, g => g.SymbolContrast, (g, v) => g.SymbolContrast = v);
        Add("一维码", "调制比 MOD", "modulation", linear, g => g.LinearModulation, (g, v) => g.LinearModulation = v);
        Add("一维码", "缺陷度 Defects", "defects", linear, g => g.LinearDefects, (g, v) => g.LinearDefects = v);
        Add("一维码", "可译码度 Decodability", "decodability", linear, g => g.LinearDecodability, (g, v) => g.LinearDecodability = v);
        Add("二维码", "调制比 MOD", "modulation", matrix, g => g.MatrixModulation, (g, v) => g.MatrixModulation = v);
        Add("二维码", "轴向不均匀 AN", "axial_nonuniformity", matrix, g => g.AxialNonUniformity, (g, v) => g.AxialNonUniformity = v);
        Add("二维码", "网格不均匀 GN", "grid_nonuniformity", matrix, g => g.GridNonUniformity, (g, v) => g.GridNonUniformity = v);
        Add("字符", "边缘锐度", "edge_sharpness", text, g => g.TextEdgeSharpness, (g, v) => g.TextEdgeSharpness = v);
        Add("字符", "笔画宽度变异", "stroke_variation", text, g => g.TextStrokeVariation, (g, v) => g.TextStrokeVariation = v);
        Add("字符", "笔画空洞率", "void_ratio", text, g => g.TextVoidRatio, (g, v) => g.TextVoidRatio = v);
        Add("字符", "杂点面积比", "spots", text, g => g.TextSpotRatio, (g, v) => g.TextSpotRatio = v);
        Add("字符", "识别置信度", "ocr_confidence", text, g => g.TextConfidence, (g, v) => g.TextConfidence = v);
        Add("字符", "单字差异（字库）", "glyph_difference", text, g => g.GlyphDifference, (g, v) => g.GlyphDifference = v);
        Add("图形", "相关度 NCC", "correlation", graphic, g => g.GraphicCorrelation, (g, v) => g.GraphicCorrelation = v);
        Add("通用", "缺陷面积 / 允许面积", "", Array.Empty<EZoneKind>(), g => g.DefectAreaRatio, (g, v) => g.DefectAreaRatio = v);
        RefreshCurrentValues();
    }

    /// <summary>“当前值”列：取工作台最近一次检测里同类区域该指标最差的一个，用当前阈值重新定级。</summary>
    private void RefreshCurrentValues()
    {
        InspectionReport? report = _session.Report;
        CurrentSource = report == null ? "当前值：工作台还没有检测结果" : $"当前值来自工作台最近一次检测：{_session.ImageName}";
        foreach (ThresholdRow row in Thresholds)
        {
            double? value = null;
            if (report != null && row.MetricKey.Length > 0)
            {
                QualityMetric? worst = report.Zones
                    .Where(z => row.Kinds.Length == 0 || row.Kinds.Contains(z.Kind))
                    .SelectMany(z => z.Quality?.Metrics ?? new List<QualityMetric>())
                    .Where(m => m.Key == row.MetricKey && m.Applicable && !m.Informational)
                    .OrderBy(m => m.Grade)
                    .FirstOrDefault();
                value = worst?.Value;
            }

            row.Remember(value);
        }
    }

    private void ResetThresholds()
    {
        if (!_session.Dialogs.Confirm("把全部评级阈值恢复为默认值？（反射率标定保留）", "恢复默认"))
        {
            return;
        }

        ReflectanceCalibration keep = _session.Recipe.Grading.Calibration;
        _session.Recipe.Grading = new GradingProfile { Calibration = keep };
        _session.NotifyRecipeEdited();
        BuildThresholdRows();
        RaiseCalibration();
        _session.Status = "评级阈值已恢复默认（反射率标定保留）";
    }

    /// <summary>同一批图分别用基线阈值和当前阈值检测，列出判定变化。</summary>
    private async Task PreviewAsync()
    {
        string[] files = _session.Dialogs.PickImages("选择用于比较的图像（良品与不良品都放一些）");
        if (files.Length == 0)
        {
            return;
        }

        InspectionRecipe current = _session.SnapshotRecipe();
        InspectionRecipe before = _session.SnapshotRecipe();
        before.Grading = Clone(_baseline);
        LabelInspector inspector = new(_session.Host.CreateEngines());
        var rows = new List<GradingPreviewRow>();
        int changed = 0;
        using (_session.BeginBusy($"阈值影响预览：{files.Length} 张…"))
        {
            foreach (string f in files)
            {
                GrayImage gray = await Task.Run(() => BitmapIO.LoadGray(f));
                InspectionReport a = await inspector.InspectAsync(new InspectionRequest(gray, before));
                InspectionReport b = await inspector.InspectAsync(new InspectionRequest(gray, current));
                string change = a.Verdict == b.Verdict ? "" : $"{VerdictPresentation.ToText(a.Verdict)} → {VerdictPresentation.ToText(b.Verdict)}";
                if (change.Length > 0)
                {
                    changed++;
                }

                rows.Add(new GradingPreviewRow(Path.GetFileName(f), VerdictPresentation.ToText(a.Verdict), VerdictPresentation.ToTone(a.Verdict), VerdictPresentation.ToText(b.Verdict), VerdictPresentation.ToTone(b.Verdict), change));
            }
        }

        PreviewRows.ReplaceAll(rows.OrderByDescending(r => r.Change.Length > 0).ToList());
        PreviewText = changed == 0 ? $"{files.Length} 张图的判定都没有变化。" : $"{files.Length} 张图中 {changed} 张判定改变（排在前面）。";
    }

    private static GradingProfile Clone(GradingProfile g)
    {
        return JsonSerializer.Deserialize<GradingProfile>(JsonSerializer.Serialize(g, JsonOptions.Default), JsonOptions.Default) ?? new GradingProfile();
    }
}
