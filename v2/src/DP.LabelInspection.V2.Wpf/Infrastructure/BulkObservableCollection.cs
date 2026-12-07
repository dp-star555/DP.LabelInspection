using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DP.LabelInspection.V2.Wpf.Infrastructure;

/// <summary>
/// 支持整批替换的可观察集合：一次检测可能产生几十到几百条结果/标记，逐条 Add 会让表格和画布逐条重排版；
/// <see cref="ReplaceAll"/> 只发一次 Reset 通知，界面只刷新一次。
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (T item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
