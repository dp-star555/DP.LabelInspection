using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>热力图色带。</summary>
public enum HeatmapRamp
{
    /// <summary>透明 → 橙：良品波动、差异图。</summary>
    Heat,

    /// <summary>灰度（不透明）：均值图。</summary>
    Gray,

    /// <summary>非零即蓝色斜纹感的半透明：排除区。</summary>
    Mask,
}

/// <summary>
/// 把一张数值图（行主序 float）按色带画出来，放在 <see cref="ImageViewport"/> 内用 Canvas.Left/Top + Width/Height 定位。
/// 只在数据变化时重建位图，缩放时不重算。
/// </summary>
public class HeatmapLayer : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(float[]), typeof(HeatmapLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    public static readonly DependencyProperty MapWidthProperty = DependencyProperty.Register(
        nameof(MapWidth), typeof(int), typeof(HeatmapLayer), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    public static readonly DependencyProperty MaxValueProperty = DependencyProperty.Register(
        nameof(MaxValue), typeof(double), typeof(HeatmapLayer), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    public static readonly DependencyProperty RampProperty = DependencyProperty.Register(
        nameof(Ramp), typeof(HeatmapRamp), typeof(HeatmapLayer), new FrameworkPropertyMetadata(HeatmapRamp.Heat, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    private WriteableBitmap? _bitmap;

    static HeatmapLayer()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(HeatmapLayer), new UIPropertyMetadata(false));
    }

    public float[]? Values
    {
        get { return (float[]?)GetValue(ValuesProperty); }
        set { SetValue(ValuesProperty, value); }
    }

    /// <summary>数值图宽度（高度 = Values.Length / MapWidth）。</summary>
    public int MapWidth
    {
        get { return (int)GetValue(MapWidthProperty); }
        set { SetValue(MapWidthProperty, value); }
    }

    /// <summary>色带上限；0 = 取数据最大值。</summary>
    public double MaxValue
    {
        get { return (double)GetValue(MaxValueProperty); }
        set { SetValue(MaxValueProperty, value); }
    }

    public HeatmapRamp Ramp
    {
        get { return (HeatmapRamp)GetValue(RampProperty); }
        set { SetValue(RampProperty, value); }
    }

    /// <summary>生成 BGRA 像素（公开以便单独测试/导出）。</summary>
    public static byte[] Colorize(float[] values, double max, HeatmapRamp ramp)
    {
        if (max <= 0)
        {
            foreach (float v in values)
            {
                max = Math.Max(max, v);
            }

            max = Math.Max(max, 1e-6);
        }

        var px = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            double t = Math.Clamp(values[i] / max, 0, 1);
            int o = i * 4;
            switch (ramp)
            {
                case HeatmapRamp.Gray:
                    byte g = (byte)(t * 255);
                    px[o] = g;
                    px[o + 1] = g;
                    px[o + 2] = g;
                    px[o + 3] = 255;
                    break;
                case HeatmapRamp.Mask:
                    if (t > 0)
                    {
                        px[o] = 216;
                        px[o + 1] = 78;
                        px[o + 2] = 29;
                        px[o + 3] = 120;
                    }

                    break;
                default:
                    // 预乘 alpha：橙色 #EA580C
                    double a = 0.15 + (0.8 * t);
                    px[o] = (byte)(12 * a);
                    px[o + 1] = (byte)(88 * a);
                    px[o + 2] = (byte)(234 * a);
                    px[o + 3] = (byte)(255 * a);
                    break;
            }
        }

        return px;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_bitmap != null)
        {
            dc.DrawImage(_bitmap, new Rect(RenderSize));
        }
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var layer = (HeatmapLayer)d;
        float[]? values = layer.Values;
        int w = layer.MapWidth;
        if (values == null || w <= 0 || values.Length < w || values.Length % w != 0)
        {
            layer._bitmap = null;
            return;
        }

        int h = values.Length / w;
        var bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, w, h), Colorize(values, layer.MaxValue, layer.Ramp), w * 4, 0);
        bmp.Freeze();
        layer._bitmap = bmp;
    }
}
