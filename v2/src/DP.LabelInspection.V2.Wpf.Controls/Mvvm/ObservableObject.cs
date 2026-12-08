using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DP.LabelInspection.V2.Wpf.Controls.Mvvm;

/// <summary>属性通知基类。</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    protected void RaiseMany(params string[] names)
    {
        foreach (string n in names)
        {
            Raise(n);
        }
    }
}
