using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>
/// 可折叠分组：标题 + 右侧一行摘要（折叠时也能看到当前设置），点击标题展开/收起。
/// 用于把“常用”与“高级”设置分开，长页面不必一直滚动。
/// </summary>
public class Section : Expander
{
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(nameof(Summary), typeof(string), typeof(Section), new PropertyMetadata(""));

    public static readonly DependencyProperty IsAdvancedProperty = DependencyProperty.Register(nameof(IsAdvanced), typeof(bool), typeof(Section), new PropertyMetadata(false));

    static Section()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Section), new FrameworkPropertyMetadata(typeof(Section)));
    }

    /// <summary>标题右侧的灰字摘要。</summary>
    public string Summary
    {
        get { return (string)GetValue(SummaryProperty); }
        set { SetValue(SummaryProperty, value); }
    }

    /// <summary>高级分组：标题前显示“高级”小标记。</summary>
    public bool IsAdvanced
    {
        get { return (bool)GetValue(IsAdvancedProperty); }
        set { SetValue(IsAdvancedProperty, value); }
    }
}

/// <summary>
/// 表单行：左侧标签 + 右侧输入，标签列宽由祖先上的 <see cref="LabelWidthProperty"/> 统一（可继承），
/// 一个分组里所有输入框左边对齐。<see cref="Hint"/> 显示为输入下方的小字说明。
/// </summary>
public class FieldRow : ContentControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(FieldRow), new PropertyMetadata(""));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(FieldRow), new PropertyMetadata(""));

    /// <summary>标签列宽，可设在任意祖先上（例如整个设置页设一次）。</summary>
    public static readonly DependencyProperty LabelWidthProperty = DependencyProperty.RegisterAttached(
        "LabelWidth", typeof(double), typeof(FieldRow), new FrameworkPropertyMetadata(96.0, FrameworkPropertyMetadataOptions.Inherits));

    static FieldRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FieldRow), new FrameworkPropertyMetadata(typeof(FieldRow)));
    }

    public string Label
    {
        get { return (string)GetValue(LabelProperty); }
        set { SetValue(LabelProperty, value); }
    }

    public string Hint
    {
        get { return (string)GetValue(HintProperty); }
        set { SetValue(HintProperty, value); }
    }

    public double LabelWidth
    {
        get { return (double)GetValue(LabelWidthProperty); }
        set { SetValue(LabelWidthProperty, value); }
    }

    public static double GetLabelWidth(DependencyObject d)
    {
        return (double)d.GetValue(LabelWidthProperty);
    }

    public static void SetLabelWidth(DependencyObject d, double value)
    {
        d.SetValue(LabelWidthProperty, value);
    }
}

/// <summary>点击后在下方弹出自身 ContextMenu 的按钮（“更多 ▾”菜单），把不常用的操作收起来。</summary>
/// <remarks>不覆盖 DefaultStyleKey：没有合并 Theme.xaml 时退回系统按钮外观；合并后用 Theme.xaml 里基于 Button 的样式。</remarks>
public class MenuButton : Button
{
    protected override void OnClick()
    {
        base.OnClick();
        if (ContextMenu == null)
        {
            return;
        }

        ContextMenu.PlacementTarget = this;
        ContextMenu.Placement = PlacementMode.Bottom;
        ContextMenu.DataContext = DataContext;
        ContextMenu.IsOpen = true;
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // 右键不弹；统一由左键打开，位置固定在按钮下方。
        e.Handled = true;
    }
}

/// <summary>
/// 步骤条：横向显示“第几步 · 名称 · 一行说明”，完成的打勾、当前的高亮；点击一步执行它的命令。
/// ItemsSource 为 <see cref="StepItem"/>。
/// </summary>
public class StepBar : ItemsControl
{
    static StepBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StepBar), new FrameworkPropertyMetadata(typeof(StepBar)));
    }
}

/// <summary>页面标题栏：图标 + 标题 + 一句话说明（这一页做什么），右侧放本页的主要操作（Content）。</summary>
public class PageHeader : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    /// <summary>Segoe MDL2 Assets 图标字。</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    static PageHeader()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PageHeader), new FrameworkPropertyMetadata(typeof(PageHeader)));
    }

    public string Title
    {
        get { return (string)GetValue(TitleProperty); }
        set { SetValue(TitleProperty, value); }
    }

    public string Description
    {
        get { return (string)GetValue(DescriptionProperty); }
        set { SetValue(DescriptionProperty, value); }
    }

    public string Icon
    {
        get { return (string)GetValue(IconProperty); }
        set { SetValue(IconProperty, value); }
    }
}

/// <summary>空状态：大图标 + 标题 + 说明 + 下方按钮（Content），在列表/视窗还没有内容时告诉用户下一步做什么。</summary>
public class EmptyState : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(EmptyState), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(EmptyState), new PropertyMetadata(""));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(EmptyState), new PropertyMetadata(""));

    static EmptyState()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState), new FrameworkPropertyMetadata(typeof(EmptyState)));
    }

    public string Title
    {
        get { return (string)GetValue(TitleProperty); }
        set { SetValue(TitleProperty, value); }
    }

    public string Description
    {
        get { return (string)GetValue(DescriptionProperty); }
        set { SetValue(DescriptionProperty, value); }
    }

    public string Icon
    {
        get { return (string)GetValue(IconProperty); }
        set { SetValue(IconProperty, value); }
    }
}

/// <summary>快捷键说明的一行。</summary>
public sealed class ShortcutItem
{
    public ShortcutItem(string keys, string action)
    {
        Keys = keys;
        Action = action;
    }

    public string Keys { get; }

    public string Action { get; }
}

/// <summary>步骤状态。</summary>
public enum StepState
{
    Todo,
    Current,
    Done,
}

/// <summary>步骤条的一步。</summary>
public sealed class StepItem
{
    public int Number { get; init; }

    public string Label { get; init; } = "";

    /// <summary>一行状态说明（例如“已打开 4.bmp”“3 个区域”）。</summary>
    public string Detail { get; init; } = "";

    public StepState State { get; init; }

    /// <summary>点击执行（可空）。</summary>
    public ICommand? Command { get; init; }

    public object? CommandParameter { get; init; }

    public string ToolTip { get; init; } = "";

    public bool IsDone
    {
        get { return State == StepState.Done; }
    }

    public bool IsCurrent
    {
        get { return State == StepState.Current; }
    }
}
