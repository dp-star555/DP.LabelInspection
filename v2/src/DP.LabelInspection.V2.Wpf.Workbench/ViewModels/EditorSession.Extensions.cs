using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Geometry;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Review;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>
/// 会话的扩展部分：彩色图、几何矫正（可选预处理）、颜色参考采集、复核队列。
/// 原图（相机给的）与工作图（矫正后，区域坐标所在的图）分开保存：检测在工作图上做，复核样本保存原图，
/// 回归时按配方重新矫正，与线上节点的处理一致。
/// </summary>
public sealed partial class EditorSession
{
    private BitmapSource? _rawBitmap;
    private GrayImage? _rawGray;
    private ColorImage? _rawColor;
    private ColorImage? _color;
    private bool _rectified;
    private string _geometryText = "";
    private bool _autoQueueReview = true;
    private bool _queueFailToo;
    private ReviewStore? _reviews;
    private SynchronizationContext? _ui;

    /// <summary>复核样本加入队列后触发（在界面线程）。</summary>
    public event EventHandler<ReviewCase>? ReviewCaptured;

    public Option<ERectifyMode>[] RectifyModeOptions { get; private set; } = Array.Empty<Option<ERectifyMode>>();

    public Option<ECylinderAxis>[] AxisOptions { get; private set; } = Array.Empty<Option<ECylinderAxis>>();

    public ICommand CaptureColorCommand { get; private set; } = null!;

    public ICommand FixRectifyOutputCommand { get; private set; } = null!;

    private void InitializeExtensions()
    {
        _ui = SynchronizationContext.Current;
        RectifyModeOptions = new[]
        {
            new Option<ERectifyMode>(ERectifyMode.None, "不矫正"),
            new Option<ERectifyMode>(ERectifyMode.Perspective, "透视"),
            new Option<ERectifyMode>(ERectifyMode.Cylinder, "柱面"),
        };
        AxisOptions = new[]
        {
            new Option<ECylinderAxis>(ECylinderAxis.Vertical, "竖直（瓶子竖放）"),
            new Option<ECylinderAxis>(ECylinderAxis.Horizontal, "水平（瓶子横放）"),
        };
        CaptureColorCommand = new RelayCommand(CaptureColor, () => !IsBusy && SelectedZone is { IsColor: true } && _color != null);
        FixRectifyOutputCommand = new AsyncRelayCommand(FixRectifyOutputAsync, ShowError, () => !IsBusy && _rawGray != null && _recipe.Rectify.Mode != ERectifyMode.None);
        ImageChanged += (_, _) => RaiseMany(nameof(HasColor), nameof(ColorStatus));
    }

    // ---------------- 图像 ----------------

    /// <summary>当前彩色工作图（与 <see cref="Gray"/> 像素对应）；灰度相机为空。</summary>
    public ColorImage? Color
    {
        get { return _color; }
    }

    /// <summary>相机原图（未矫正）。节点试运行用它，与线上输入一致。</summary>
    public GrayImage? RawGray
    {
        get { return _rawGray; }
    }

    public ColorImage? RawColor
    {
        get { return _rawColor; }
    }

    public bool HasColor
    {
        get { return _color != null; }
    }

    public string ColorStatus
    {
        get
        {
            if (_gray == null)
            {
                return "";
            }

            return _color != null ? "彩色图：颜色区可检测" : "灰度图：颜色区会报“无彩色图”";
        }
    }

    // ---------------- 几何矫正 ----------------

    public Option<ERectifyMode> SelectedRectifyMode
    {
        get { return Array.Find(RectifyModeOptions, o => o.Value == _recipe.Rectify.Mode) ?? RectifyModeOptions[0]; }
        set
        {
            if (value == null || value.Value == _recipe.Rectify.Mode)
            {
                return;
            }

            if (Zones.Count > 0 && !Dialogs.Confirm(
                    "切换矫正方式后，检测用的图像会变（尺寸和位置都可能变化），已画的区域需要重新核对。\n\n继续？", "几何矫正"))
            {
                Raise(nameof(SelectedRectifyMode));
                return;
            }

            _recipe.Rectify.Mode = value.Value;
            _recipe.Rectify.OutputWidth = 0;
            _recipe.Rectify.OutputHeight = 0;
            MarkDirty();
            RaiseRectify();
            _ = FixRectifyOutputSafeAsync();
        }
    }

    public bool IsRectifyOn
    {
        get { return _recipe.Rectify.Mode != ERectifyMode.None; }
    }

    public bool IsCylinder
    {
        get { return _recipe.Rectify.Mode == ERectifyMode.Cylinder; }
    }

    public Option<ECylinderAxis> SelectedAxis
    {
        get { return Array.Find(AxisOptions, o => o.Value == _recipe.Rectify.Axis) ?? AxisOptions[0]; }
        set
        {
            if (value != null && value.Value != _recipe.Rectify.Axis)
            {
                _recipe.Rectify.Axis = value.Value;
                RectifyEdited(resetSize: true);
            }
        }
    }

    /// <summary>圆柱半径（原图像素，0 = 自动估计）。</summary>
    public double CylinderRadius
    {
        get { return _recipe.Rectify.CylinderRadius; }
        set
        {
            if (Math.Abs(value - _recipe.Rectify.CylinderRadius) > 1e-9)
            {
                _recipe.Rectify.CylinderRadius = Math.Max(0, value);
                RectifyEdited(resetSize: true);
            }
        }
    }

    public int RectifyMargin
    {
        get { return _recipe.Rectify.Margin; }
        set
        {
            if (value != _recipe.Rectify.Margin)
            {
                _recipe.Rectify.Margin = Math.Clamp(value, 0, 500);
                RectifyEdited(resetSize: true);
            }
        }
    }

    public string RectifyOutputText
    {
        get
        {
            RectifySettings s = _recipe.Rectify;
            if (s.Mode == ERectifyMode.None)
            {
                return "不矫正：直接在相机原图上检测";
            }

            return s.OutputWidth > 0 && s.OutputHeight > 0
                ? $"输出 {s.OutputWidth}×{s.OutputHeight}（固定）"
                : "输出尺寸未固定：每张图按标签实际尺寸输出，人工区域可能错位";
        }
    }

    public string GeometryText
    {
        get { return _geometryText; }
        private set { Set(ref _geometryText, value); }
    }

    private void RaiseRectify()
    {
        RaiseMany(nameof(SelectedRectifyMode), nameof(IsRectifyOn), nameof(IsCylinder), nameof(SelectedAxis), nameof(CylinderRadius),
            nameof(RectifyMargin), nameof(RectifyOutputText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RectifyEdited(bool resetSize)
    {
        if (resetSize)
        {
            _recipe.Rectify.OutputWidth = 0;
            _recipe.Rectify.OutputHeight = 0;
        }

        MarkDirty();
        RaiseRectify();
        _ = FixRectifyOutputSafeAsync();
    }

    private async Task FixRectifyOutputSafeAsync()
    {
        try
        {
            await FixRectifyOutputAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    /// <summary>按当前图重新矫正，并把输出尺寸固定为本张图的结果（之后每张图都输出同一尺寸）。</summary>
    private async Task FixRectifyOutputAsync()
    {
        if (_rawGray == null)
        {
            return;
        }

        if (_recipe.Rectify.Mode != ERectifyMode.None)
        {
            _recipe.Rectify.OutputWidth = 0;
            _recipe.Rectify.OutputHeight = 0;
        }

        await ApplyGeometryAsync();
        if (_gray != null)
        {
            if (_recipe.Rectify.Mode != ERectifyMode.None && _rectified)
            {
                _recipe.Rectify.OutputWidth = _gray.Width;
                _recipe.Rectify.OutputHeight = _gray.Height;
            }

            _recipe.ImageWidth = _gray.Width;
            _recipe.ImageHeight = _gray.Height;
            MarkDirty();
        }

        RaiseRectify();
        ClearResults();
        RequestFit();
        ImageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按配方的矫正设置，从原图得到工作图（灰度、彩色、显示用位图）。</summary>
    private async Task ApplyGeometryAsync()
    {
        if (_rawGray == null)
        {
            return;
        }

        RectifySettings s = _recipe.Rectify.Clone();
        if (s.Mode == ERectifyMode.None)
        {
            UseRaw();
            GeometryText = "";
            return;
        }

        GrayImage raw = _rawGray;
        ColorImage? rawColor = _rawColor;
        RectifyResult r = await Task.Run(() => Rectifier.Apply(raw, rawColor, s));
        if (!r.Ok)
        {
            UseRaw();
            GeometryText = "矫正失败：" + r.Message;
            Warnings.Add(GeometryText + "（显示原图；检测时会判“矫正失败”）");
            return;
        }

        _gray = r.Gray!;
        _color = r.Color;
        _rectified = true;
        Image = r.Color != null ? BitmapIO.ToBitmap(r.Color) : BitmapIO.ToBitmap(r.Gray!);
        GeometryText = s.Mode == ERectifyMode.Perspective
            ? $"已透视矫正：{raw.Width}×{raw.Height} → {r.Gray!.Width}×{r.Gray.Height}"
            : $"已柱面展开：{raw.Width}×{raw.Height} → {r.Gray!.Width}×{r.Gray.Height}";
        RaiseMany(nameof(Gray), nameof(Color), nameof(HasColor), nameof(ColorStatus));
    }

    private void UseRaw()
    {
        _gray = _rawGray;
        _color = _rawColor;
        _rectified = false;
        Image = _rawBitmap;
        RaiseMany(nameof(Gray), nameof(Color), nameof(HasColor), nameof(ColorStatus));
    }

    /// <summary>
    /// 返回一个“按当前配方准备样张”的加载器（可在后台线程调用）：读图 → 按矫正设置矫正。
    /// 字库制作、良品模型等页面加载样张时用它，保证样张与检测时的图在同一坐标系。
    /// </summary>
    public Func<string, GrayImage> CreateRecipeLoader()
    {
        RectifySettings s = _recipe.Rectify.Clone();
        return path =>
        {
            BitmapSource b = BitmapIO.Load(path);
            GrayImage gray = BitmapIO.ToGray(b);
            if (s.Mode == ERectifyMode.None)
            {
                return gray;
            }

            RectifyResult r = Rectifier.Apply(gray, null, s);
            return r.Ok ? r.Gray! : throw new InvalidDataException(Path.GetFileName(path) + "：" + r.Message);
        };
    }

    /// <summary>按当前配方矫正一张已在内存中的图（失败返回 null）。</summary>
    public (GrayImage Gray, ColorImage? Color)? PrepareForRecipe(GrayImage gray, ColorImage? color)
    {
        RectifySettings s = _recipe.Rectify;
        if (s.Mode == ERectifyMode.None)
        {
            return (gray, color);
        }

        RectifyResult r = Rectifier.Apply(gray, color, s.Clone());
        return r.Ok ? (r.Gray!, r.Color) : null;
    }

    /// <summary>配方整体替换后：重新按新配方矫正当前图。</summary>
    private void OnRecipeApplied()
    {
        RaiseRectify();
        if (_rawGray != null)
        {
            _ = ReapplyGeometryAsync();
        }
    }

    private async Task ReapplyGeometryAsync()
    {
        try
        {
            await ApplyGeometryAsync();
            RequestFit();
            ImageChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    // ---------------- 颜色参考 ----------------

    /// <summary>以当前图上选中颜色区的颜色为参考（良品图上采集）。</summary>
    private void CaptureColor()
    {
        if (SelectedZone is not { IsColor: true } zone || _color == null || _gray == null)
        {
            Status = "请先打开彩色图并选中一个颜色区";
            return;
        }

        ColorCheckOptions o = zone.Model.Options.Color;
        (double R, double G, double B)? white = null;
        if (o.WhiteBalance)
        {
            white = ColorChecker.PaperWhite(_color, LabelRegionFinder.Find(_gray)?.Bounds);
            if (white == null)
            {
                Dialogs.ShowError("图像太暗，找不到纸面白，无法做白平衡。可关闭“白平衡”后再采集，或改善照明。");
                return;
            }
        }

        ColorMeasurement? m = ColorChecker.Measure(_color, zone.Model.Rect, white, o.Target);
        if (m == null || m.Pixels == 0)
        {
            Dialogs.ShowError(o.Target == EColorTarget.Ink
                ? "区域内没有与纸面不同的颜色。请把区域框在色块/彩色印刷上，或改为“整块区域”。"
                : "区域太小，无法测量颜色");
            return;
        }

        zone.SetColorReference(m.Color, m.Coverage);
        Status = $"已采集参考颜色：L {m.Color.L:F1}  a {m.Color.A:F1}  b {m.Color.B:F1}，覆盖率 {m.Coverage:P0}";
    }

    // ---------------- 复核队列 ----------------

    /// <summary>检测结果为“复核”时自动保存原图与报告到复核队列。</summary>
    public bool AutoQueueReview
    {
        get { return _autoQueueReview; }
        set { Set(ref _autoQueueReview, value); }
    }

    /// <summary>NG 也进复核队列（用于核对误判）。</summary>
    public bool QueueFailToo
    {
        get { return _queueFailToo; }
        set { Set(ref _queueFailToo, value); }
    }

    /// <summary>工作台的复核目录（独立软件的数据目录下）。</summary>
    public ReviewStore Reviews
    {
        get { return _reviews ??= new ReviewStore(_host.ReviewDirectory); }
    }

    private void CaptureForReview(InspectionReport report, GrayImage gray, ColorImage? color, string? originalPath, string source)
    {
        if (!IsAppMode || !_autoQueueReview)
        {
            return;
        }

        bool wanted = report.Verdict == EVerdict.Review || (_queueFailToo && report.Verdict == EVerdict.Fail);
        if (!wanted)
        {
            return;
        }

        ReviewStore store = Reviews;
        SynchronizationContext? ui = _ui;
        _ = Task.Run(() =>
        {
            try
            {
                ReviewCase? c = store.Add(report, gray, color, originalPath, source);
                if (c != null)
                {
                    if (ui != null)
                    {
                        ui.Post(_ => ReviewCaptured?.Invoke(this, c), null);
                    }
                    else
                    {
                        ReviewCaptured?.Invoke(this, c);
                    }
                }
            }
            catch (Exception ex)
            {
                // 复核样本保存失败不影响检测本身。
                if (ui != null)
                {
                    ui.Post(_ => Status = "复核样本保存失败：" + ex.Message, null);
                }
            }
        });
    }
}
