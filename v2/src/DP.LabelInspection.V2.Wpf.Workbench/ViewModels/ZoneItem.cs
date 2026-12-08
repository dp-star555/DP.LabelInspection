using System;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>可编辑区域：直接写回配方中的 <see cref="Zone"/>，保存配方时无需再同步。</summary>
public sealed class ZoneItem : ObservableObject, IEditableRegion
{
    private bool _isSelected;
    private EVerdict? _verdict;
    private string _caption = "";

    public ZoneItem(Zone zone)
    {
        Model = zone;
    }

    /// <summary>任何字段被编辑后触发（会话据此标记“未保存”并清除该区域上次结果）。</summary>
    public event EventHandler? Edited;

    public Zone Model { get; }

    public string Id
    {
        get { return Model.Id; }
    }

    public string Name
    {
        get { return Model.Name; }
        set
        {
            Update(() => Model.Name = value);
            Raise(nameof(Label));
        }
    }

    public string Label
    {
        get { return $"{Model.DisplayName} · {Model.Kind.ToDisplay()}"; }
    }

    public string KindText
    {
        get { return Model.Kind.ToDisplay(); }
    }

    public EZoneKind Kind
    {
        get { return Model.Kind; }
        set
        {
            Update(() => Model.Kind = value);
            RaiseMany(nameof(Label), nameof(KindText), nameof(Tone), nameof(IsText), nameof(IsCode), nameof(IsBlank), nameof(IsGraphic), nameof(IsColor));
        }
    }

    public bool IsText
    {
        get { return Model.Kind is EZoneKind.Text or EZoneKind.Auto; }
    }

    public bool IsCode
    {
        get { return Model.Kind.IsCode() || Model.Kind == EZoneKind.Auto; }
    }

    public bool IsBlank
    {
        get { return Model.Kind == EZoneKind.Blank; }
    }

    public bool IsGraphic
    {
        get { return Model.Kind == EZoneKind.Graphic; }
    }

    public bool IsColor
    {
        get { return Model.Kind == EZoneKind.Color; }
    }

    // ---------------- 颜色区 ----------------

    public double MaxDeltaE
    {
        get { return Model.Options.Color.MaxDeltaE; }
        set { Update(() => Model.Options.Color.MaxDeltaE = Math.Clamp(value, 0.5, 50)); }
    }

    public double MinCoverageRatio
    {
        get { return Model.Options.Color.MinCoverageRatio; }
        set { Update(() => Model.Options.Color.MinCoverageRatio = Math.Clamp(value, 0, 1)); }
    }

    public bool ColorInkOnly
    {
        get { return Model.Options.Color.Target == Quality.EColorTarget.Ink; }
        set { Update(() => Model.Options.Color.Target = value ? Quality.EColorTarget.Ink : Quality.EColorTarget.Whole); }
    }

    public bool ColorWhiteBalance
    {
        get { return Model.Options.Color.WhiteBalance; }
        set { Update(() => Model.Options.Color.WhiteBalance = value); }
    }

    public bool HasColorReference
    {
        get { return Model.Options.Color.HasReference; }
    }

    public string ColorReferenceText
    {
        get
        {
            Quality.ColorCheckOptions c = Model.Options.Color;
            return !c.HasReference ? "未采集参考颜色" : $"参考 {c.Reference}" + (c.ReferenceCoverage > 0 ? $" · 面积 {c.ReferenceCoverage:P0}" : "");
        }
    }

    /// <summary>参考颜色的显示色（Lab → sRGB 近似）。</summary>
    public System.Windows.Media.Color ColorSwatch
    {
        get
        {
            Quality.ColorCheckOptions c = Model.Options.Color;
            if (!c.HasReference)
            {
                return System.Windows.Media.Colors.Transparent;
            }

            (byte r, byte g, byte b) = LabToSrgb(c.Reference);
            return System.Windows.Media.Color.FromRgb(r, g, b);
        }
    }

    public void SetColorReference(LabColor color, double coverage)
    {
        Quality.ColorCheckOptions c = Model.Options.Color;
        c.HasReference = true;
        c.ReferenceL = Math.Round(color.L, 2);
        c.ReferenceA = Math.Round(color.A, 2);
        c.ReferenceB = Math.Round(color.B, 2);
        c.ReferenceCoverage = Math.Round(coverage, 4);
        RaiseMany(nameof(HasColorReference), nameof(ColorReferenceText), nameof(ColorSwatch));
        OnEdited();
    }

    private static (byte, byte, byte) LabToSrgb(LabColor lab)
    {
        double fy = (lab.L + 16) / 116;
        double fx = fy + lab.A / 500;
        double fz = fy - lab.B / 200;
        static double Inv(double t) => t * t * t > 216.0 / 24389 ? t * t * t : (116 * t - 16) / (24389.0 / 27);
        double x = 0.95047 * Inv(fx);
        double y = lab.L > 8 ? Math.Pow(fy, 3) : lab.L / (24389.0 / 27);
        double z = 1.08883 * Inv(fz);
        double r = 3.2404542 * x - 1.5371385 * y - 0.4985314 * z;
        double g = -0.9692660 * x + 1.8760108 * y + 0.0415560 * z;
        double b = 0.0556434 * x - 0.2040259 * y + 1.0572252 * z;
        static byte Gamma(double c)
        {
            c = Math.Clamp(c, 0, 1);
            double v = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            return (byte)Math.Round(v * 255);
        }

        return (Gamma(r), Gamma(g), Gamma(b));
    }

    public double X
    {
        get { return Model.Rect.X; }
    }

    public double Y
    {
        get { return Model.Rect.Y; }
    }

    public double Width
    {
        get { return Model.Rect.Width; }
    }

    public double Height
    {
        get { return Model.Rect.Height; }
    }

    public string RectText
    {
        get { return $"{Model.Rect.X}, {Model.Rect.Y}  {Model.Rect.Width}×{Model.Rect.Height}"; }
    }

    public bool Recognize
    {
        get { return (Model.Tasks & EZoneTasks.Recognize) != 0; }
        set { Update(() => Model.Tasks = value ? Model.Tasks | EZoneTasks.Recognize : Model.Tasks & ~EZoneTasks.Recognize); }
    }

    public bool Grade
    {
        get { return (Model.Tasks & EZoneTasks.Grade) != 0; }
        set { Update(() => Model.Tasks = value ? Model.Tasks | EZoneTasks.Grade : Model.Tasks & ~EZoneTasks.Grade); }
    }

    public string? Expected
    {
        get { return Model.Content.Expected; }
        set { Update(() => Model.Content.Expected = string.IsNullOrEmpty(value) ? null : value); }
    }

    public string? Pattern
    {
        get { return Model.Content.Pattern; }
        set { Update(() => Model.Content.Pattern = string.IsNullOrEmpty(value) ? null : value); }
    }

    public EGrade MinGrade
    {
        get { return Model.Options.MinGrade; }
        set { Update(() => Model.Options.MinGrade = value); }
    }

    public double MinConfidence
    {
        get { return Model.Options.MinConfidence; }
        set { Update(() => Model.Options.MinConfidence = Math.Clamp(value, 0, 1)); }
    }

    public bool MultiLine
    {
        get { return Model.Options.MultiLine; }
        set { Update(() => Model.Options.MultiLine = value); }
    }

    public EBarcodeSymbology Symbology
    {
        get { return Model.Options.Symbology; }
        set { Update(() => Model.Options.Symbology = value); }
    }

    public int ExpectedCount
    {
        get { return Model.Options.ExpectedCount; }
        set { Update(() => Model.Options.ExpectedCount = Math.Max(1, value)); }
    }

    public bool CheckQuietZone
    {
        get { return Model.Options.CheckQuietZone; }
        set { Update(() => Model.Options.CheckQuietZone = value); }
    }

    /// <summary>一维码标准宽高比（空 = 不检查横向压缩）。</summary>
    public string ReferenceAspectText
    {
        get { return Model.Options.BarcodeReferenceAspect is double a ? a.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : ""; }
        set
        {
            double? v = double.TryParse((value ?? "").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && d > 0 ? d : null;
            Update(() => Model.Options.BarcodeReferenceAspect = v);
            Raise(nameof(ReferenceAspectText));
        }
    }

    public int MaxSpotArea
    {
        get { return Model.Options.MaxSpotArea; }
        set { Update(() => Model.Options.MaxSpotArea = Math.Max(1, value)); }
    }

    public int MaxDefectArea
    {
        get { return Model.Options.MaxDefectArea; }
        set { Update(() => Model.Options.MaxDefectArea = Math.Max(1, value)); }
    }

    public bool HasReference
    {
        get { return !string.IsNullOrEmpty(Model.Options.ReferenceImage); }
    }

    public string GlyphText
    {
        get
        {
            return string.IsNullOrEmpty(Model.Options.GlyphLibraryId)
                ? "未绑定字库：不做单字比对"
                : $"字库 {Model.Options.GlyphLibraryId} r{Model.Options.GlyphLibraryRevision}";
        }
    }

    public bool HasGlyphLibrary
    {
        get { return !string.IsNullOrEmpty(Model.Options.GlyphLibraryId); }
    }

    public void SetGlyphBinding(string? id, int revision)
    {
        Model.Options.GlyphLibraryId = id;
        Model.Options.GlyphLibraryRevision = revision;
        RaiseMany(nameof(GlyphText), nameof(HasGlyphLibrary));
        OnEdited();
    }

    public bool HasAnomalyModel
    {
        get { return Model.Options.AnomalyModel != null; }
    }

    public string AnomalyText
    {
        get
        {
            Anomaly.AnomalyModel? m = Model.Options.AnomalyModel;
            return m == null ? "未训练" : $"{m.SampleCount} 张良品 · {m.TrainedAt:MM-dd HH:mm}";
        }
    }

    public void SetAnomalyModel(Anomaly.AnomalyModel? model)
    {
        Model.Options.AnomalyModel = model;
        RaiseMany(nameof(HasAnomalyModel), nameof(AnomalyText));
        OnEdited();
    }

    public bool IsSelected
    {
        get { return _isSelected; }
        set { Set(ref _isSelected, value); }
    }

    public EVerdict? Verdict
    {
        get { return _verdict; }
        set
        {
            if (Set(ref _verdict, value))
            {
                Raise(nameof(Tone));
                Raise(nameof(VerdictText));
            }
        }
    }

    public string VerdictText
    {
        get { return VerdictPresentation.ToText(_verdict); }
    }

    /// <summary>有结果时按判定着色，否则按区域类型（编辑态统一用强调色/中性色）。</summary>
    public Tone Tone
    {
        get
        {
            if (_verdict.HasValue)
            {
                return VerdictPresentation.ToTone(_verdict);
            }

            return Model.Kind switch
            {
                EZoneKind.Ignore => Tone.Neutral,
                EZoneKind.Blank => Tone.Imaging,
                EZoneKind.Graphic => Tone.Error,
                EZoneKind.Color => Tone.Review,
                _ => Tone.Accent,
            };
        }
    }

    public string Caption
    {
        get { return _caption; }
        set { Set(ref _caption, value); }
    }

    public void SetBounds(int x, int y, int width, int height)
    {
        var rect = new ImageRect(Math.Max(0, x), Math.Max(0, y), Math.Max(4, width), Math.Max(4, height));
        if (rect == Model.Rect)
        {
            return;
        }

        Model.Rect = rect;
        RaiseMany(nameof(X), nameof(Y), nameof(Width), nameof(Height), nameof(RectText));
        OnEdited();
    }

    public void SetReference(string? encoded)
    {
        Model.Options.ReferenceImage = encoded;
        Raise(nameof(HasReference));
        OnEdited();
    }

    public void ClearResult()
    {
        Verdict = null;
        Caption = "";
    }

    private void Update(Action apply)
    {
        apply();
        OnEdited();
    }

    private void OnEdited()
    {
        Edited?.Invoke(this, EventArgs.Empty);
    }
}
