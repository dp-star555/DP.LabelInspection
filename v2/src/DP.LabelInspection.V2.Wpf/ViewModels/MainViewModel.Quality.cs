using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Imaging;
using DP.LabelInspection.V2.Wpf.Infrastructure;
using DP.LabelInspection.V2.Zones;
using Microsoft.Win32;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>质量相关的扩展功能：单字字库、良品统计模型、评级阈值与反射率标定。</summary>
public sealed partial class MainViewModel
{
    private GlyphLibraryStore _glyphStore = null!;

    /// <summary>字库目录（本机）。配方只记录字库 Id 与版本，换机时需要一并拷贝该目录。</summary>
    public string GlyphDirectory
    {
        get { return _glyphStore.Directory; }
    }

    public ObservableCollection<ThresholdRow> Thresholds { get; } = new();

    public ICommand CaptureGlyphsCommand { get; private set; } = null!;

    public ICommand UseLatestGlyphsCommand { get; private set; } = null!;

    public ICommand UnbindGlyphsCommand { get; private set; } = null!;

    public ICommand TrainAnomalyCommand { get; private set; } = null!;

    public ICommand ClearAnomalyCommand { get; private set; } = null!;

    public ICommand MeasureCalibrationCommand { get; private set; } = null!;

    /// <summary>整标良品训练：多张同版式良品图训练整张标签的统计模型（码与可变内容自动排除）。</summary>
    public ICommand TrainLabelModelCommand { get; private set; } = null!;

    public ICommand ClearLabelModelCommand { get; private set; } = null!;

    public string LabelModelText
    {
        get
        {
            AnomalyModel? m = _recipe.LabelModel;
            return m == null
                ? "未训练（可选：用 ≥3 张良品训练后，可检出断笔、污渍、墨点等无需逐区设置的缺陷）"
                : $"已训练：{m.SampleCount} 张良品，区域 {_recipe.LabelModelRect}，笔画约 {m.StrokeWidth:F1}px，最大允许异常 {m.MaxDefectArea}px，训练于 {m.TrainedAt:yyyy-MM-dd HH:mm}";
        }
    }

    public bool DetectLabelRegion
    {
        get { return _recipe.AutoZoning.DetectLabelRegion; }
        set
        {
            _recipe.AutoZoning.DetectLabelRegion = value;
            MarkDirty();
            Raise();
        }
    }

    public bool DetectFadedCodes
    {
        get { return _recipe.AutoZoning.DetectFadedCodes; }
        set
        {
            _recipe.AutoZoning.DetectFadedCodes = value;
            MarkDirty();
            Raise();
        }
    }

    public bool DetectOrientation
    {
        get { return _recipe.AutoZoning.DetectOrientation; }
        set
        {
            _recipe.AutoZoning.DetectOrientation = value;
            MarkDirty();
            Raise();
        }
    }

    public bool Deskew
    {
        get { return _recipe.AutoZoning.Deskew; }
        set
        {
            _recipe.AutoZoning.Deskew = value;
            MarkDirty();
            Raise();
        }
    }

    public bool Denoise
    {
        get { return _recipe.AutoZoning.Denoise; }
        set
        {
            _recipe.AutoZoning.Denoise = value;
            MarkDirty();
            Raise();
        }
    }

    public ICommand ResetThresholdsCommand { get; private set; } = null!;

    public bool CalibrationEnabled
    {
        get { return _recipe.Grading.Calibration.Enabled; }
        set { EditCalibration(c => c.Enabled = value); }
    }

    public double CalMeasuredDark
    {
        get { return _recipe.Grading.Calibration.MeasuredDark; }
        set { EditCalibration(c => c.MeasuredDark = Math.Clamp(value, 0, 255)); }
    }

    public double CalMeasuredLight
    {
        get { return _recipe.Grading.Calibration.MeasuredLight; }
        set { EditCalibration(c => c.MeasuredLight = Math.Clamp(value, 0, 255)); }
    }

    public double CalReferenceDark
    {
        get { return _recipe.Grading.Calibration.ReferenceDark; }
        set { EditCalibration(c => c.ReferenceDark = Math.Clamp(value, 0, 100)); }
    }

    public double CalReferenceLight
    {
        get { return _recipe.Grading.Calibration.ReferenceLight; }
        set { EditCalibration(c => c.ReferenceLight = Math.Clamp(value, 0, 100)); }
    }

    public string CalibrationText
    {
        get
        {
            ReflectanceCalibration c = _recipe.Grading.Calibration;
            if (!c.Enabled)
            {
                return "未启用：反射率 = 灰度/255";
            }

            return c.IsValid
                ? $"灰度 {c.MeasuredDark:F0}→{c.ReferenceDark:F1}%，{c.MeasuredLight:F0}→{c.ReferenceLight:F1}%"
                : "标定无效（亮暗实测灰度差需 ≥ 10，且亮块标称值大于暗块），按未标定处理";
        }
    }

    public double MinEdgeContrast
    {
        get { return _recipe.Grading.MinEdgeContrast; }
        set
        {
            _recipe.Grading.MinEdgeContrast = Math.Clamp(value, 0, 100);
            MarkDirty();
            Raise();
        }
    }

    private void InitializeQualityFeatures()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DP.LabelInspection.V2", "glyphs");
        _glyphStore = new GlyphLibraryStore(root);
        InvalidateInspector();
        CaptureGlyphsCommand = new RelayCommand(CaptureGlyphs, () => !IsBusy && SelectedZone != null && _gray != null);
        UseLatestGlyphsCommand = new RelayCommand(UseLatestGlyphs, () => !IsBusy && SelectedZone != null && SelectedZone.GlyphLibraryId.Length > 0);
        UnbindGlyphsCommand = new RelayCommand(() => SelectedZone?.SetGlyphBinding(null, 0), () => !IsBusy && SelectedZone != null && SelectedZone.GlyphLibraryId.Length > 0);
        TrainAnomalyCommand = new AsyncRelayCommand(TrainAnomalyAsync, ShowError, () => !IsBusy && SelectedZone != null);
        ClearAnomalyCommand = new RelayCommand(() => SelectedZone?.SetAnomalyModel(null), () => !IsBusy && SelectedZone != null && SelectedZone.HasAnomalyModel);
        TrainLabelModelCommand = new AsyncRelayCommand(TrainLabelModelAsync, ShowError, () => !IsBusy);
        ClearLabelModelCommand = new RelayCommand(ClearLabelModel, () => !IsBusy && _recipe.LabelModel != null);
        MeasureCalibrationCommand = new RelayCommand(MeasureCalibration, () => !IsBusy && SelectedZone != null && _gray != null);
        ResetThresholdsCommand = new RelayCommand(ResetThresholds, () => !IsBusy);
        RefreshGradingView();
    }

    private void RefreshGradingView()
    {
        GradingProfile g = _recipe.Grading;
        Thresholds.Clear();
        void Add(string group, string name, Func<GradeThresholds> get, Action<GradeThresholds> set)
        {
            Thresholds.Add(new ThresholdRow(group, name, get, set, MarkDirty));
        }

        Add("一维码", "符号反差 SC(%)", () => g.SymbolContrast, v => g.SymbolContrast = v);
        Add("一维码", "调制比 MOD", () => g.LinearModulation, v => g.LinearModulation = v);
        Add("一维码", "缺陷度 Defects", () => g.LinearDefects, v => g.LinearDefects = v);
        Add("一维码", "可译码度 Decodability", () => g.LinearDecodability, v => g.LinearDecodability = v);
        Add("二维码", "调制比 MOD", () => g.MatrixModulation, v => g.MatrixModulation = v);
        Add("二维码", "轴向不均匀 AN", () => g.AxialNonUniformity, v => g.AxialNonUniformity = v);
        Add("二维码", "网格不均匀 GN", () => g.GridNonUniformity, v => g.GridNonUniformity = v);
        Add("字符", "边缘锐度", () => g.TextEdgeSharpness, v => g.TextEdgeSharpness = v);
        Add("字符", "笔画宽度变异", () => g.TextStrokeVariation, v => g.TextStrokeVariation = v);
        Add("字符", "笔画空洞率", () => g.TextVoidRatio, v => g.TextVoidRatio = v);
        Add("字符", "杂点面积比", () => g.TextSpotRatio, v => g.TextSpotRatio = v);
        Add("字符", "识别置信度", () => g.TextConfidence, v => g.TextConfidence = v);
        Add("字符", "单字差异", () => g.GlyphDifference, v => g.GlyphDifference = v);
        Add("图形", "相关度 NCC", () => g.GraphicCorrelation, v => g.GraphicCorrelation = v);
        Add("通用", "缺陷面积/允许面积", () => g.DefectAreaRatio, v => g.DefectAreaRatio = v);
        foreach (string p in new[] { nameof(CalibrationEnabled), nameof(CalMeasuredDark), nameof(CalMeasuredLight), nameof(CalReferenceDark), nameof(CalReferenceLight), nameof(CalibrationText), nameof(MinEdgeContrast) })
        {
            Raise(p);
        }
    }

    private void EditCalibration(Action<ReflectanceCalibration> apply)
    {
        apply(_recipe.Grading.Calibration);
        MarkDirty();
        foreach (string p in new[] { nameof(CalibrationEnabled), nameof(CalMeasuredDark), nameof(CalMeasuredLight), nameof(CalReferenceDark), nameof(CalReferenceLight), nameof(CalibrationText) })
        {
            Raise(p);
        }
    }

    private void ResetThresholds()
    {
        ReflectanceCalibration keep = _recipe.Grading.Calibration;
        _recipe.Grading = new GradingProfile { Calibration = keep };
        MarkDirty();
        RefreshGradingView();
        Status = "评级阈值已恢复默认（反射率标定保留）";
    }

    /// <summary>把选中区域当作校准卡：取 2%/98% 分位灰度作为暗/亮块实测值，标称反射率由用户填写。</summary>
    private void MeasureCalibration()
    {
        if (SelectedZone == null || _gray == null)
        {
            return;
        }

        ImageRect r = SelectedZone.Model.Rect.ClampTo(_gray.Width, _gray.Height);
        if (r.Width < 4 || r.Height < 4)
        {
            Status = "区域不在图像内";
            return;
        }

        byte[] px = _gray.Crop(r).Pixels.OrderBy(v => v).ToArray();
        double dark = px[(int)(px.Length * 0.02)];
        double light = px[Math.Min(px.Length - 1, (int)(px.Length * 0.98))];
        if (light - dark < 10)
        {
            Status = $"所选区域亮暗差太小（{dark:F0}/{light:F0}），请框选同时包含校准卡暗块与亮块的区域";
            return;
        }

        EditCalibration(c =>
        {
            c.MeasuredDark = dark;
            c.MeasuredLight = light;
            c.Enabled = true;
        });
        Status = $"已测得暗块灰度 {dark:F0}、亮块灰度 {light:F0}；请确认暗/亮块标称反射率";
    }

    /// <summary>
    /// 从当前图像采集选中字符区的单字字库。字符身份取最近一次检测的识别结果，没有则取固定期望值；
    /// 每次采集都发布新版本（旧版本不变），并把区域绑定到新版本。
    /// </summary>
    private void CaptureGlyphs()
    {
        if (SelectedZone == null || _gray == null)
        {
            return;
        }

        Zone zone = SelectedZone.Model;
        if (zone.Kind != EZoneKind.Text)
        {
            Status = "单字字库只能从字符区采集";
            return;
        }

        string? text = _report?.Zones.FirstOrDefault(z => z.ZoneId == zone.Id)?.Recognition?.Text;
        string source = "识别结果";
        if (string.IsNullOrWhiteSpace(text))
        {
            text = zone.Content.Expected;
            source = "固定期望值";
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            Status = "请先对当前良品图检测一次（获得识别结果），或填写固定期望值，再采集字库";
            return;
        }

        string id = SelectedZone.GlyphLibraryId.Length > 0 ? SelectedZone.GlyphLibraryId : SanitizeId(_recipe.Name);
        List<GlyphReference> glyphs = GlyphComparer.CaptureZone(_gray, zone.Rect, zone.Options.MultiLine, text, Path.GetFileName(_imagePath));
        int latest = _glyphStore.LatestRevision(id);
        GlyphLibrary lib = _glyphStore.Publish(id, _recipe.Name, latest, glyphs);
        SelectedZone.SetGlyphBinding(lib.Id, lib.Revision);
        Status = $"已按{source}“{text.Replace("\n", " ")}”采集 {glyphs.Count} 个字到字库 {lib.Id} r{lib.Revision}（共 {lib.Glyphs.Count} 字），区域已绑定该版本";
    }

    private void UseLatestGlyphs()
    {
        if (SelectedZone == null)
        {
            return;
        }

        int latest = _glyphStore.LatestRevision(SelectedZone.GlyphLibraryId);
        if (latest <= 0)
        {
            Status = $"字库 {SelectedZone.GlyphLibraryId} 不存在（目录 {GlyphDirectory}）";
            return;
        }

        SelectedZone.SetGlyphBinding(SelectedZone.GlyphLibraryId, latest);
        Status = $"区域已改为绑定字库 {SelectedZone.GlyphLibraryId} r{latest}";
    }

    private static string SanitizeId(string name)
    {
        string s = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray()).Trim('_');
        return s.Length == 0 ? "glyphs" : s;
    }

    /// <summary>选择多张良品图训练选中区域的统计模型；启用锚点时先按锚点修正每张图的区域位置。</summary>
    private async Task TrainAnomalyAsync()
    {
        if (SelectedZone == null)
        {
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = $"选择至少 {AnomalyTrainer.MinSamples} 张良品图（同一版式）",
            Multiselect = true,
            Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*",
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        if (dlg.FileNames.Length < AnomalyTrainer.MinSamples)
        {
            Status = $"至少需要 {AnomalyTrainer.MinSamples} 张良品（已选 {dlg.FileNames.Length} 张）";
            return;
        }

        ZoneViewModel target = SelectedZone;
        ImageRect zoneRect = target.Model.Rect;
        Recipes.AnchorSettings anchor = _recipe.Anchor;
        IsBusy = true;
        try
        {
            Status = $"正在用 {dlg.FileNames.Length} 张良品训练 {target.Name} …";
            AnomalyModel? previous = target.Model.Options.AnomalyModel;
            AnomalyModel model = await Task.Run(() =>
            {
                var samples = new List<(GrayImage, ImageRect)>();
                GrayImage? anchorTemplate = anchor.Enabled && anchor.Template != null ? ImageOps.DecodeReference(anchor.Template) : null;
                foreach (string f in dlg.FileNames)
                {
                    GrayImage g = WpfImageConverter.ToGray(WpfImageConverter.LoadBitmap(f));
                    ImageRect r = zoneRect;
                    if (anchorTemplate != null)
                    {
                        MatchResult m = TemplateMatcher.Search(g, anchorTemplate, anchor.Rect.X, anchor.Rect.Y, anchor.SearchRadius);
                        if (m.Score < anchor.MinScore)
                        {
                            throw new InvalidOperationException($"{Path.GetFileName(f)} 锚点定位失败（相关度 {m.Score:F2}），不能作为良品样本");
                        }

                        r = r.Offset(m.X - anchor.Rect.X, m.Y - anchor.Rect.Y);
                    }

                    samples.Add((g, r));
                }

                return AnomalyTrainer.Train(samples, anchorTemplate != null ? 6 : 12);
            });

            // 训练后检测时区域已按锚点修正，搜索半径回到小值；保留用户调过的判定参数。
            model.SearchRadius = 6;
            if (previous != null)
            {
                model.Sigma = previous.Sigma;
                model.MinDifference = previous.MinDifference;
                model.MaxDefectArea = previous.MaxDefectArea;
            }

            target.SetAnomalyModel(model);
            Status = $"{target.Name} 已用 {model.SampleCount} 张良品训练统计模型";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ClearLabelModel()
    {
        _recipe.LabelModel = null;
        _recipe.LabelModelRect = default;
        MarkDirty();
        Raise(nameof(LabelModelText));
        Status = "已清除整标良品模型";
    }

    /// <summary>选择多张同版式良品图训练整标模型（自动找纸面、全局+分块配准、按笔画宽设定容差与允许面积）。</summary>
    private async Task TrainLabelModelAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = $"选择至少 {AnomalyTrainer.MinSamples} 张整标良品图（同一版式、同一相机）",
            Multiselect = true,
            Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*",
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        if (dlg.FileNames.Length < AnomalyTrainer.MinSamples)
        {
            Status = $"至少需要 {AnomalyTrainer.MinSamples} 张良品（已选 {dlg.FileNames.Length} 张）";
            return;
        }

        IsBusy = true;
        try
        {
            Status = $"正在用 {dlg.FileNames.Length} 张良品训练整标模型 …";
            string[] files = dlg.FileNames;
            (AnomalyModel model, ImageRect rect) = await Task.Run(() =>
            {
                var goods = files.Select(f => WpfImageConverter.ToGray(WpfImageConverter.LoadBitmap(f))).ToList();
                return AnomalyTrainer.TrainLabel(goods);
            });
            _recipe.LabelModel = model;
            _recipe.LabelModelRect = rect;
            MarkDirty();
            Raise(nameof(LabelModelText));
            Status = $"整标良品模型已训练：{model.SampleCount} 张，区域 {rect}（每次检测都与之比对；码与绑定内容按可变内容排除）";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
