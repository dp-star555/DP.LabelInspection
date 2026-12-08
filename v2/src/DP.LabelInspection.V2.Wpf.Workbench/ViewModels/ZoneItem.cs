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
            RaiseMany(nameof(Label), nameof(KindText), nameof(Tone), nameof(IsText), nameof(IsCode), nameof(IsBlank), nameof(IsGraphic));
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
