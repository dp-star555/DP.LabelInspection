using DP.LabelInspection.V2.Wpf.Controls.Mvvm;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>分段选择/筛选芯片的一个选项（标签可变，例如带数量）。</summary>
public sealed class Option<T> : ObservableObject
{
    private string _label;

    public Option(T value, string label)
    {
        Value = value;
        _label = label;
    }

    public T Value { get; }

    public string Label
    {
        get { return _label; }
        set { Set(ref _label, value); }
    }

    public override string ToString()
    {
        return _label;
    }
}
