using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Wpf.ViewModels;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>
/// 图像与区域画布：空白处拖动新建区域，点击选择，拖动移动，拖右下角缩放；
/// Ctrl+滚轮以鼠标为中心缩放，Delete 删除，方向键微调（Shift 调尺寸）。坐标始终为原图像素。
/// </summary>
public partial class ZoneCanvas : UserControl
{
    private enum DragMode
    {
        None,
        Create,
        Move,
        Resize,
    }

    private DragMode _mode;
    private Point _start;
    private ImageRect _origin;
    private ZoneViewModel? _target;

    public ZoneCanvas()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old)
            {
                old.FitRequested -= OnFitRequested;
            }

            if (e.NewValue is MainViewModel vm)
            {
                vm.FitRequested += OnFitRequested;
            }
        };
        KeyDown += OnKeyDown;
    }

    private MainViewModel? Vm
    {
        get { return DataContext as MainViewModel; }
    }

    private void OnFitRequested(object? sender, EventArgs e)
    {
        if (Vm == null || Scroller.ActualWidth <= 0)
        {
            return;
        }

        double z = Math.Min((Scroller.ActualWidth - 24) / Vm.ImageWidth, (Scroller.ActualHeight - 24) / Vm.ImageHeight);
        Vm.Zoom = Math.Max(0.05, z);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Vm == null || !Vm.IsEditable || Vm.Image == null)
        {
            return;
        }

        Focus();
        _start = Clamp(e.GetPosition(Surface));
        var source = e.OriginalSource as FrameworkElement;
        _target = source?.DataContext as ZoneViewModel;
        if (_target != null)
        {
            Vm.SelectedZone = _target;
            _origin = _target.Model.Rect;
            _mode = Equals(source?.Tag, "resize") ? DragMode.Resize : DragMode.Move;
        }
        else
        {
            Vm.SelectedZone = null;
            _mode = DragMode.Create;
            Canvas.SetLeft(Rubber, _start.X);
            Canvas.SetTop(Rubber, _start.Y);
            Rubber.Width = 0;
            Rubber.Height = 0;
            Rubber.Visibility = Visibility.Visible;
        }

        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_mode == DragMode.None || Vm == null)
        {
            return;
        }

        Point p = Clamp(e.GetPosition(Surface));
        int dx = (int)Math.Round(p.X - _start.X);
        int dy = (int)Math.Round(p.Y - _start.Y);
        switch (_mode)
        {
            case DragMode.Create:
                Canvas.SetLeft(Rubber, Math.Min(p.X, _start.X));
                Canvas.SetTop(Rubber, Math.Min(p.Y, _start.Y));
                Rubber.Width = Math.Abs(p.X - _start.X);
                Rubber.Height = Math.Abs(p.Y - _start.Y);
                break;
            case DragMode.Move when _target != null:
                int nx = Math.Clamp(_origin.X + dx, 0, (int)Vm.ImageWidth - _origin.Width);
                int ny = Math.Clamp(_origin.Y + dy, 0, (int)Vm.ImageHeight - _origin.Height);
                _target.SetRect(new ImageRect(nx, ny, _origin.Width, _origin.Height));
                break;
            case DragMode.Resize when _target != null:
                _target.SetRect(new ImageRect(_origin.X, _origin.Y, Math.Max(6, _origin.Width + dx), Math.Max(6, _origin.Height + dy)));
                break;
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == DragMode.Create && Vm != null)
        {
            Rubber.Visibility = Visibility.Collapsed;
            Point p = Clamp(e.GetPosition(Surface));
            var r = ImageRect.FromBounds(
                (int)Math.Round(Math.Min(p.X, _start.X)),
                (int)Math.Round(Math.Min(p.Y, _start.Y)),
                (int)Math.Round(Math.Max(p.X, _start.X)),
                (int)Math.Round(Math.Max(p.Y, _start.Y)));
            if (r.Width >= 6 && r.Height >= 6)
            {
                Vm.AddZone(r);
            }
        }

        _mode = DragMode.None;
        _target = null;
        Surface.ReleaseMouseCapture();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Vm == null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        Point before = e.GetPosition(Surface);
        Point viewport = e.GetPosition(Scroller);
        Vm.Zoom = e.Delta > 0 ? Vm.Zoom * 1.2 : Vm.Zoom / 1.2;
        Scroller.UpdateLayout();
        Scroller.ScrollToHorizontalOffset(before.X * Vm.Zoom - viewport.X);
        Scroller.ScrollToVerticalOffset(before.Y * Vm.Zoom - viewport.Y);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        ZoneViewModel? z = Vm?.SelectedZone;
        if (z == null || Vm == null || !Vm.IsEditable)
        {
            return;
        }

        if (e.Key == Key.Delete)
        {
            if (Vm.DeleteZoneCommand.CanExecute(null))
            {
                Vm.DeleteZoneCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        int step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 10 : 1;
        bool size = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        ImageRect r = z.Model.Rect;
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

        z.SetRect(size ? new ImageRect(r.X, r.Y, Math.Max(6, r.Width + dx), Math.Max(6, r.Height + dy)) : r.Offset(dx, dy));
        e.Handled = true;
    }

    private Point Clamp(Point p)
    {
        double w = Vm?.ImageWidth ?? Surface.ActualWidth;
        double h = Vm?.ImageHeight ?? Surface.ActualHeight;
        return new Point(Math.Clamp(p.X, 0, w), Math.Clamp(p.Y, 0, h));
    }
}
