using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>
/// 界面组织：设置分组的折叠摘要、工作台步骤引导条、空状态。只读配方与当前状态，不改检测逻辑。
/// </summary>
public sealed partial class EditorSession
{
    private static readonly string[] SummaryNames =
    {
        nameof(SummaryAutoZoning), nameof(SummaryImaging), nameof(SummaryRectify), nameof(SummaryAnchor),
        nameof(SummaryPolicy), nameof(SummaryModels), nameof(SummaryTrend), nameof(SummaryReviewQueue),
        nameof(ZoneCountText), nameof(HasZones), nameof(BindingCountText),
    };

    private bool _raisingLayout;
    private IReadOnlyList<StepItem> _guideSteps = Array.Empty<StepItem>();

    /// <summary>结果表里双击一行：选中对应区域并切到“区域”页。</summary>
    public ICommand ShowResultZoneCommand { get; private set; } = null!;

    private void InitializeLayout()
    {
        ShowResultZoneCommand = new RelayCommand(ShowResultZone);
        PropertyChanged += OnLayoutSourceChanged;
        Zones.CollectionChanged += OnLayoutCollectionChanged;
        Bindings.CollectionChanged += OnLayoutCollectionChanged;
        RebuildGuide();
    }

    // ---------------- 设置分组摘要（分组折叠时也能看到当前值） ----------------

    public string SummaryAutoZoning
    {
        get
        {
            AutoZoningOptions a = _recipe.AutoZoning;
            var parts = new List<string>();
            if (a.DetectLabelRegion)
            {
                parts.Add("纸面定位");
            }

            if (a.DetectFadedCodes)
            {
                parts.Add("褪色码");
            }

            parts.Add("最低 " + a.DefaultMinGrade);
            return string.Join(" · ", parts);
        }
    }

    public string SummaryImaging
    {
        get
        {
            AutoZoningOptions a = _recipe.AutoZoning;
            var parts = new List<string>();
            if (a.DetectOrientation)
            {
                parts.Add("自动方向");
            }

            if (a.Deskew)
            {
                parts.Add("纠偏");
            }

            if (a.Denoise)
            {
                parts.Add("降噪");
            }

            parts.Add("成像问题→" + VerdictPresentation.ToText(_recipe.Policy.PoorImage));
            return string.Join(" · ", parts);
        }
    }

    public string SummaryRectify
    {
        get { return SelectedRectifyMode.Label; }
    }

    public string SummaryAnchor
    {
        get { return _recipe.Anchor.Enabled ? $"已设置 · ±{_recipe.Anchor.SearchRadius}px" : "未设置"; }
    }

    public string SummaryPolicy
    {
        get { return $"缺数据→{VerdictPresentation.ToText(_recipe.Policy.MissingJobData)} · 超时 {_recipe.Policy.ZoneTimeoutMs}ms"; }
    }

    public string SummaryModels
    {
        get
        {
            bool model = _recipe.LabelModel != null;
            bool calib = _recipe.Grading.Calibration.Enabled;
            return (model ? "整标模型 ✓" : "无整标模型") + " · " + (calib ? "已标定" : "未标定");
        }
    }

    public string SummaryTrend
    {
        get { return _recipe.Trend.Enabled ? $"开 · 基线 {_recipe.Trend.BaselineCount} 张" : "关"; }
    }

    public string SummaryReviewQueue
    {
        get { return !_autoQueueReview ? "关" : _queueFailToo ? "复核 + NG" : "复核"; }
    }

    public bool HasZones
    {
        get { return Zones.Count > 0; }
    }

    public string ZoneCountText
    {
        get { return Zones.Count == 0 ? "还没有区域" : $"{Zones.Count} 个区域"; }
    }

    public string BindingCountText
    {
        get { return Bindings.Count == 0 ? "未绑定下发数据" : $"{Bindings.Count} 条绑定"; }
    }

    // ---------------- 步骤引导：打开图像 → 区域 → 检测 → 保存 ----------------

    /// <summary>工作台顶部的步骤条。完成的打勾，第一个没完成的高亮为当前步骤。</summary>
    public IReadOnlyList<StepItem> GuideSteps
    {
        get { return _guideSteps; }
    }

    private void RebuildGuide()
    {
        bool hasImage = HasImage;
        bool hasZones = Zones.Count > 0 || _recipe.ZoningMode == EZoningMode.Auto;
        bool ran = HasReport;
        bool saved = _recipePath != null && !_dirty;
        bool[] done = { hasImage, hasZones, ran, saved };
        int current = Array.IndexOf(done, false);

        StepState StateOf(int i)
        {
            return done[i] ? StepState.Done : i == current ? StepState.Current : StepState.Todo;
        }

        string zoneDetail = _recipe.ZoningMode == EZoningMode.Auto && Zones.Count == 0
            ? "自动分区模式，可不画"
            : Zones.Count == 0 ? "点“自动分区”或在图上拖动" : $"{Zones.Count} 个区域";
        string runDetail = !ran ? "F5" : VerdictText + (_report != null ? $" · {_report.ElapsedMs:F0} ms" : "");

        _guideSteps = new[]
        {
            new StepItem
            {
                Number = 1, Label = "打开图像", State = StateOf(0), Command = OpenImageCommand,
                Detail = hasImage ? ImageName : "Ctrl+O 或拖入", ToolTip = "打开一张良品样张（Ctrl+O，也可以直接拖进窗口）",
            },
            new StepItem
            {
                Number = 2, Label = "划分区域", State = StateOf(1), Command = AutoZoneCommand, Detail = zoneDetail,
                ToolTip = "点击自动分区；也可以在图上空白处拖动画区域，再在右侧设类型和内容",
            },
            new StepItem
            {
                Number = 3, Label = "检测", State = StateOf(2), Command = RunCommand, Detail = runDetail,
                ToolTip = "检测当前图像（F5），看结果表和图上标记是否符合预期",
            },
            new StepItem
            {
                Number = 4, Label = "保存配方", State = StateOf(3), Command = SaveRecipeCommand,
                Detail = saved ? RecipeFileText : _dirty ? "有未保存改动" : "Ctrl+S",
                ToolTip = "保存配方（Ctrl+S）",
            },
        };
        _raisingLayout = true;
        try
        {
            Raise(nameof(GuideSteps));
        }
        finally
        {
            _raisingLayout = false;
        }
    }

    private static readonly HashSet<string> GuideSources = new()
    {
        nameof(Image), nameof(HasImage), nameof(Report), nameof(HasReport), nameof(IsDirty), nameof(Title),
        nameof(RecipeFileText), nameof(SelectedMode), nameof(VerdictText),
    };

    private void OnLayoutSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_raisingLayout || e.PropertyName == null)
        {
            return;
        }

        if (GuideSources.Contains(e.PropertyName))
        {
            RebuildGuide();
        }

        RaiseLayout();
    }

    private void OnLayoutCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildGuide();
        RaiseLayout();
    }

    /// <summary>刷新摘要文字。步骤条只在 <see cref="RebuildGuide"/> 换了新列表时通知，避免每次属性变化都重建。</summary>
    private void RaiseLayout()
    {
        _raisingLayout = true;
        try
        {
            RaiseMany(SummaryNames);
        }
        finally
        {
            _raisingLayout = false;
        }
    }

    private void ShowResultZone(object? parameter)
    {
        ResultRow? row = parameter as ResultRow ?? SelectedResult;
        if (row?.ZoneId == null)
        {
            return;
        }

        ZoneItem? zone = Zones.FirstOrDefault(z => z.Id == row.ZoneId);
        if (zone != null)
        {
            SelectedZone = zone;
            RightTab = 0;
        }
    }
}
