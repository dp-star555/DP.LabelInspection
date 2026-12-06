using System;
using System.Windows.Media;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Converters;
using DP.LabelInspection.V2.Wpf.Infrastructure;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>区域的可编辑视图模型；直接写回 Zone 模型，配方保存时无需再同步。</summary>
public sealed class ZoneViewModel : ObservableObject
{
    private bool _isSelected;
    private EVerdict? _verdict;
    private string _resultText = "";

    public ZoneViewModel(Zone zone)
    {
        Model = zone;
    }

    public event EventHandler? Edited;

    public Zone Model { get; }

    public string Id
    {
        get { return Model.Id; }
    }

    public string Name
    {
        get { return Model.Name; }
        set { Update(() => Model.Name = value); Raise(nameof(Label)); }
    }

    public string Label
    {
        get { return $"{Model.DisplayName} · {Model.Kind.ToDisplay()}"; }
    }

    public EZoneKind Kind
    {
        get { return Model.Kind; }
        set
        {
            Update(() => Model.Kind = value);
            Raise(nameof(Label));
            Raise(nameof(Stroke));
            Raise(nameof(IsText));
            Raise(nameof(IsCode));
            Raise(nameof(IsBlank));
            Raise(nameof(IsGraphic));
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
        set { SetRect(new ImageRect((int)Math.Round(value), Model.Rect.Y, Model.Rect.Width, Model.Rect.Height)); }
    }

    public double Y
    {
        get { return Model.Rect.Y; }
        set { SetRect(new ImageRect(Model.Rect.X, (int)Math.Round(value), Model.Rect.Width, Model.Rect.Height)); }
    }

    public double Width
    {
        get { return Model.Rect.Width; }
        set { SetRect(new ImageRect(Model.Rect.X, Model.Rect.Y, Math.Max(4, (int)Math.Round(value)), Model.Rect.Height)); }
    }

    public double Height
    {
        get { return Model.Rect.Height; }
        set { SetRect(new ImageRect(Model.Rect.X, Model.Rect.Y, Model.Rect.Width, Math.Max(4, (int)Math.Round(value)))); }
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

    public bool IsSelected
    {
        get { return _isSelected; }
        set
        {
            if (Set(ref _isSelected, value))
            {
                Raise(nameof(StrokeThickness));
            }
        }
    }

    public EVerdict? Verdict
    {
        get { return _verdict; }
        set
        {
            if (Set(ref _verdict, value))
            {
                Raise(nameof(Stroke));
            }
        }
    }

    public string ResultText
    {
        get { return _resultText; }
        set { Set(ref _resultText, value); }
    }

    public Brush Stroke
    {
        get
        {
            if (_verdict.HasValue)
            {
                return VerdictToBrushConverter.For(_verdict);
            }

            return Model.Kind switch
            {
                EZoneKind.Text => Brushes.DodgerBlue,
                EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix => Brushes.DarkOrange,
                EZoneKind.Blank => Brushes.MediumSeaGreen,
                EZoneKind.Graphic => Brushes.MediumPurple,
                EZoneKind.Ignore => Brushes.Gray,
                _ => Brushes.DeepSkyBlue,
            };
        }
    }

    public double StrokeThickness
    {
        get { return _isSelected ? 3 : 1.5; }
    }

    public void SetRect(ImageRect rect)
    {
        if (rect == Model.Rect)
        {
            return;
        }

        Model.Rect = rect;
        Raise(nameof(X));
        Raise(nameof(Y));
        Raise(nameof(Width));
        Raise(nameof(Height));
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
        ResultText = "";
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
