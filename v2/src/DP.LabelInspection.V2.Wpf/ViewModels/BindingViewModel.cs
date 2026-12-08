using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Wpf.Infrastructure;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

public sealed class BindingViewModel : ObservableObject
{
    public BindingViewModel(FieldBinding model)
    {
        Model = model;
    }

    public FieldBinding Model { get; }

    public string Name
    {
        get { return Model.Name; }
        set
        {
            Model.Name = value;
            Raise();
        }
    }

    /// <summary>空 = 自动按内容配对。</summary>
    public string? TargetZoneId
    {
        get { return Model.TargetZoneId; }
        set
        {
            Model.TargetZoneId = string.IsNullOrEmpty(value) || value == AutoTarget ? null : value;
            Raise();
        }
    }

    public const string AutoTarget = "(自动配对)";

    public EBindingSource Source
    {
        get { return Model.Source; }
        set
        {
            Model.Source = value;
            Raise();
        }
    }

    public string SourceKey
    {
        get { return Model.SourceKey; }
        set
        {
            Model.SourceKey = value;
            Raise();
        }
    }

    public EMatchMode Match
    {
        get { return Model.Match; }
        set
        {
            Model.Match = value;
            Raise();
        }
    }

    public string? ExtractPattern
    {
        get { return Model.ExtractPattern; }
        set
        {
            Model.ExtractPattern = string.IsNullOrEmpty(value) ? null : value;
            Raise();
        }
    }

    public EZoneKind ExpectedKind
    {
        get { return Model.ExpectedKind; }
        set
        {
            Model.ExpectedKind = value;
            Raise();
        }
    }

    public bool Optional
    {
        get { return Model.Optional; }
        set
        {
            Model.Optional = value;
            Raise();
        }
    }
}
