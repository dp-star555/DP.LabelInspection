using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>
/// 区域编辑层：空白处拖动新建（执行 <see cref="CreateCommand"/>，参数为 <see cref="Int32Rect"/>），点击选择、拖动移动、拖右下角缩放；
/// 方向键微调（Ctrl ×10，Shift 改尺寸），Delete 执行 <see cref="DeleteCommand"/>。坐标为图像像素，需放在 <see cref="ImageViewport"/> 内。
/// </summary>
[TemplatePart(Name = "PART_Rubber", Type = typeof(Rectangle))]
public class RegionEditor : ItemsControl
{
    public static readonly DependencyProperty SelectedRegionProperty = DependencyProperty.Register(
        nameof(SelectedRegion), typeof(object), typeof(RegionEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedChanged));

    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(
        nameof(IsEditable), typeof(bool), typeof(RegionEditor), new PropertyMetadata(true));

    public static readonly DependencyProperty CreateCommandProperty = DependencyProperty.Register(
        nameof(CreateCommand), typeof(ICommand), typeof(RegionEditor));

    public static readonly DependencyProperty DeleteCommandProperty = DependencyProperty.Register(
        nameof(DeleteCommand), typeof(ICommand), typeof(RegionEditor));

    public static readonly DependencyProperty ImageWidthProperty = DependencyProperty.Register(
        nameof(ImageWidth), typeof(double), typeof(RegionEditor), new PropertyMetadata(double.MaxValue));

    public static readonly DependencyProperty ImageHeightProperty = DependencyProperty.Register(
        nameof(ImageHeight), typeof(double), typeof(RegionEditor), new PropertyMetadata(double.MaxValue));

    private const int MinSize = 6;
    private Rectangle? _rubber;
    private Mode _mode;
    private Point _start;
    private Int32Rect _origin;
    private IEditableRegion? _target;

    static RegionEditor()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(RegionEditor), new FrameworkPropertyMetadata(typeof(RegionEditor)));
        FocusableProperty.OverrideMetadata(typeof(RegionEditor), new FrameworkPropertyMetadata(true));
    }

    private enum Mode
    {
        None,
        Create,
        Move,
        Resize,
    }

    public object? SelectedRegion
    {
        get { return GetValue(SelectedRegionProperty); }
        set { SetValue(SelectedRegionProperty, value); }
    }

    public bool IsEditable
    {
        get { return (bool)GetValue(IsEditableProperty); }
        set { SetValue(IsEditableProperty, value); }
    }

    public ICommand? CreateCommand
    {
        get { return (ICommand?)GetValue(CreateCommandProperty); }
        set { SetValue(CreateCommandProperty, value); }
    }

    public ICommand? DeleteCommand
    {
        get { return (ICommand?)GetValue(DeleteCommandProperty); }
        set { SetValue(DeleteCommandProperty, value); }
    }

    public double ImageWidth
    {
        get { return (double)GetValue(ImageWidthProperty); }
        set { SetValue(ImageWidthProperty, value); }
    }

    public double ImageHeight
    {
        get { return (double)GetValue(ImageHeightProperty); }
        set { SetValue(ImageHeightProperty, value); }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _rubber = GetTemplateChild("PART_Rubber") as Rectangle;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _start = Clamp(e.GetPosition(this));
        var source = e.OriginalSource as FrameworkElement;
        _target = source?.DataContext as IEditableRegion;
        if (_target != null && Items.Contains(_target))
        {
            SelectedRegion = _target;
            if (!IsEditable)
            {
                _target = null;
                e.Handled = true;
                return;
            }

            _origin = new Int32Rect((int)_target.X, (int)_target.Y, (int)_target.Width, (int)_target.Height);
            _mode = Equals(source?.Tag, "resize") ? Mode.Resize : Mode.Move;
        }
        else
        {
            _target = null;
            SelectedRegion = null;
            if (!IsEditable || CreateCommand == null)
            {
                return;
            }

            _mode = Mode.Create;
            if (_rubber != null)
            {
                Canvas.SetLeft(_rubber, _start.X);
                Canvas.SetTop(_rubber, _start.Y);
                _rubber.Width = 0;
                _rubber.Height = 0;
                _rubber.Visibility = Visibility.Visible;
            }
        }

        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_mode == Mode.None)
        {
            return;
        }

        Point p = Clamp(e.GetPosition(this));
        int dx = (int)Math.Round(p.X - _start.X);
        int dy = (int)Math.Round(p.Y - _start.Y);
        switch (_mode)
        {
            case Mode.Create when _rubber != null:
                Canvas.SetLeft(_rubber, Math.Min(p.X, _start.X));
                Canvas.SetTop(_rubber, Math.Min(p.Y, _start.Y));
                _rubber.Width = Math.Abs(p.X - _start.X);
                _rubber.Height = Math.Abs(p.Y - _start.Y);
                break;
            case Mode.Move when _target != null:
                int nx = (int)Math.Clamp(_origin.X + dx, 0, Math.Max(0, ImageWidth - _origin.Width));
                int ny = (int)Math.Clamp(_origin.Y + dy, 0, Math.Max(0, ImageHeight - _origin.Height));
                _target.SetBounds(nx, ny, _origin.Width, _origin.Height);
                break;
            case Mode.Resize when _target != null:
                _target.SetBounds(_origin.X, _origin.Y, Math.Max(MinSize, _origin.Width + dx), Math.Max(MinSize, _origin.Height + dy));
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_mode == Mode.Create)
        {
            if (_rubber != null)
            {
                _rubber.Visibility = Visibility.Collapsed;
            }

            Point p = Clamp(e.GetPosition(this));
            int x0 = (int)Math.Round(Math.Min(p.X, _start.X));
            int y0 = (int)Math.Round(Math.Min(p.Y, _start.Y));
            int x1 = (int)Math.Round(Math.Max(p.X, _start.X));
            int y1 = (int)Math.Round(Math.Max(p.Y, _start.Y));
            var r = new Int32Rect(x0, y0, x1 - x0, y1 - y0);
            if (r.Width >= MinSize && r.Height >= MinSize && CreateCommand?.CanExecute(r) == true)
            {
                CreateCommand.Execute(r);
            }
        }

        _mode = Mode.None;
        _target = null;
        ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (SelectedRegion is not IEditableRegion z || !IsEditable)
        {
            return;
        }

        if (e.Key == Key.Delete)
        {
            if (DeleteCommand?.CanExecute(z) == true)
            {
                DeleteCommand.Execute(z);
            }

            e.Handled = true;
            return;
        }

        int step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 10 : 1;
        bool size = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        (int dx, int dy) = e.Key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => (0, 0),
        };
        if (dx == 0 && dy == 0)
        {
            return;
        }

        if (size)
        {
            z.SetBounds((int)z.X, (int)z.Y, Math.Max(MinSize, (int)z.Width + dx), Math.Max(MinSize, (int)z.Height + dy));
        }
        else
        {
            z.SetBounds((int)z.X + dx, (int)z.Y + dy, (int)z.Width, (int)z.Height);
        }

        e.Handled = true;
    }

    private static void OnSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is IEditableRegion old)
        {
            old.IsSelected = false;
        }

        if (e.NewValue is IEditableRegion now)
        {
            now.IsSelected = true;
        }
    }

    private Point Clamp(Point p)
    {
        return new Point(Math.Clamp(p.X, 0, ImageWidth), Math.Clamp(p.Y, 0, ImageHeight));
    }
}
