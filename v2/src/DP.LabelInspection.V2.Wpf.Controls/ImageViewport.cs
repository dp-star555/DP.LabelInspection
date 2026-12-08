using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>
/// 图像视窗：深色底、按像素坐标叠加内容（<see cref="ContentControl.Content"/> 放叠加层）。
/// Ctrl+滚轮以鼠标为中心缩放，中键拖动平移；换图时自动适应窗口。
/// 子元素可绑定继承属性 <see cref="PixelSizeProperty"/>（= 1/缩放），让线宽、字号在任何缩放下保持屏幕尺寸不变。
/// </summary>
[TemplatePart(Name = "PART_Scroller", Type = typeof(ScrollViewer))]
[TemplatePart(Name = "PART_Surface", Type = typeof(FrameworkElement))]
public class ImageViewport : ContentControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ImageViewport), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(ImageViewport),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnZoomChanged, CoerceZoom));

    public static readonly DependencyProperty ImageWidthProperty = DependencyProperty.Register(
        nameof(ImageWidth), typeof(double), typeof(ImageViewport), new PropertyMetadata(800.0));

    public static readonly DependencyProperty ImageHeightProperty = DependencyProperty.Register(
        nameof(ImageHeight), typeof(double), typeof(ImageViewport), new PropertyMetadata(600.0));

    /// <summary>每改变一次（任意新值）就适应窗口一次，供视图模型请求“适应窗口”。</summary>
    public static readonly DependencyProperty FitTokenProperty = DependencyProperty.Register(
        nameof(FitToken), typeof(object), typeof(ImageViewport), new PropertyMetadata(null, (d, _) => ((ImageViewport)d).FitToView()));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(ImageViewport), new PropertyMetadata("打开图像，或把图像文件拖到这里"));

    public static readonly DependencyProperty InfoTextProperty = DependencyProperty.Register(
        nameof(InfoText), typeof(string), typeof(ImageViewport), new PropertyMetadata(""));

    /// <summary>一个屏幕像素对应的图像像素数（继承）。</summary>
    public static readonly DependencyProperty PixelSizeProperty = DependencyProperty.RegisterAttached(
        "PixelSize", typeof(double), typeof(ImageViewport), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.Inherits));

    private ScrollViewer? _scroller;
    private FrameworkElement? _surface;
    private Point? _panStart;
    private Point _panOffset;
    private bool _fitPending = true;

    static ImageViewport()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ImageViewport), new FrameworkPropertyMetadata(typeof(ImageViewport)));
    }

    public ImageViewport()
    {
        SizeChanged += (_, _) =>
        {
            if (_fitPending)
            {
                FitToView();
            }
        };
    }

    public ImageSource? Source
    {
        get { return (ImageSource?)GetValue(SourceProperty); }
        set { SetValue(SourceProperty, value); }
    }

    public double Zoom
    {
        get { return (double)GetValue(ZoomProperty); }
        set { SetValue(ZoomProperty, value); }
    }

    public double ImageWidth
    {
        get { return (double)GetValue(ImageWidthProperty); }
        private set { SetValue(ImageWidthProperty, value); }
    }

    public double ImageHeight
    {
        get { return (double)GetValue(ImageHeightProperty); }
        private set { SetValue(ImageHeightProperty, value); }
    }

    public object? FitToken
    {
        get { return GetValue(FitTokenProperty); }
        set { SetValue(FitTokenProperty, value); }
    }

    public string Placeholder
    {
        get { return (string)GetValue(PlaceholderProperty); }
        set { SetValue(PlaceholderProperty, value); }
    }

    public string InfoText
    {
        get { return (string)GetValue(InfoTextProperty); }
        private set { SetValue(InfoTextProperty, value); }
    }

    public static double GetPixelSize(DependencyObject d)
    {
        return (double)d.GetValue(PixelSizeProperty);
    }

    public static void SetPixelSize(DependencyObject d, double value)
    {
        d.SetValue(PixelSizeProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_scroller != null)
        {
            _scroller.PreviewMouseWheel -= OnWheel;
        }

        _scroller = GetTemplateChild("PART_Scroller") as ScrollViewer;
        _surface = GetTemplateChild("PART_Surface") as FrameworkElement;
        if (_scroller != null)
        {
            _scroller.PreviewMouseWheel += OnWheel;
        }

        UpdateInfo();
    }

    /// <summary>缩放到整张图可见。</summary>
    public void FitToView()
    {
        if (_scroller == null || _scroller.ActualWidth <= 0 || _scroller.ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        double z = Math.Min((_scroller.ActualWidth - 24) / ImageWidth, (_scroller.ActualHeight - 24) / ImageHeight);
        Zoom = Math.Max(0.02, z);
    }

    /// <summary>以视窗中心或指定点为中心缩放。</summary>
    public void ZoomBy(double factor, Point? viewportPoint = null)
    {
        if (_scroller == null || _surface == null)
        {
            Zoom *= factor;
            return;
        }

        Point vp = viewportPoint ?? new Point(_scroller.ViewportWidth / 2, _scroller.ViewportHeight / 2);
        Point before = _scroller.TranslatePoint(vp, _surface);
        Zoom *= factor;
        _scroller.UpdateLayout();
        Point after = _surface.TranslatePoint(before, _scroller);
        _scroller.ScrollToHorizontalOffset(_scroller.HorizontalOffset + after.X - vp.X);
        _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + after.Y - vp.Y);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle && _scroller != null)
        {
            _panStart = e.GetPosition(this);
            _panOffset = new Point(_scroller.HorizontalOffset, _scroller.VerticalOffset);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
            e.Handled = true;
        }
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_panStart is Point start && _scroller != null)
        {
            Vector d = e.GetPosition(this) - start;
            _scroller.ScrollToHorizontalOffset(_panOffset.X - d.X);
            _scroller.ScrollToVerticalOffset(_panOffset.Y - d.Y);
        }
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && _panStart != null)
        {
            _panStart = null;
            ReleaseMouseCapture();
            Cursor = null;
            e.Handled = true;
        }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _scroller == null)
        {
            return;
        }

        ZoomBy(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(_scroller));
        e.Handled = true;
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var v = (ImageViewport)d;
        if (e.NewValue is BitmapSource b)
        {
            v.ImageWidth = b.PixelWidth;
            v.ImageHeight = b.PixelHeight;
        }
        else if (e.NewValue is ImageSource s)
        {
            v.ImageWidth = s.Width;
            v.ImageHeight = s.Height;
        }

        v.FitToView();
        v.UpdateInfo();
    }

    private static object CoerceZoom(DependencyObject d, object value)
    {
        double z = (double)value;
        return double.IsNaN(z) || z <= 0 ? 1.0 : Math.Clamp(z, 0.02, 16);
    }

    private static void OnZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var v = (ImageViewport)d;
        SetPixelSize(v, 1 / (double)e.NewValue);
        RenderOptions.SetBitmapScalingMode(v, (double)e.NewValue >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        v.UpdateInfo();
    }

    private void UpdateInfo()
    {
        InfoText = Source == null ? "" : $"{ImageWidth:F0} × {ImageHeight:F0} · {Zoom * 100:F0}%";
    }
}
