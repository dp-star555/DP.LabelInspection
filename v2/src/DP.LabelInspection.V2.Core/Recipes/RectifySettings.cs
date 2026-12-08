namespace DP.LabelInspection.V2.Recipes;

/// <summary>几何矫正方式。</summary>
public enum ERectifyMode
{
    /// <summary>不矫正（默认）。</summary>
    None = 0,

    /// <summary>透视矫正：相机斜拍，标签成梯形 / 任意四边形，按纸面四边拉回矩形。</summary>
    Perspective = 1,

    /// <summary>柱面展开：标签贴在瓶子、线缆、管子上，按圆柱半径把弧面展平。</summary>
    Cylinder = 2,
}

/// <summary>圆柱轴线方向（在图像中）。</summary>
public enum ECylinderAxis
{
    /// <summary>瓶子竖放：左右两侧被压缩。</summary>
    Vertical = 0,

    /// <summary>瓶子横放：上下两侧被压缩。</summary>
    Horizontal = 1,
}

/// <summary>
/// 可选的几何矫正（预处理）。开启后整张图先矫正，再做全部检测；区域坐标、报告坐标都在矫正后的图上。
/// 输出尺寸固定（配方建立时按当前图确定），所以每张图矫正后的标签都落在同一位置，人工区域不会因摆放差异错位。
/// </summary>
public sealed class RectifySettings
{
    public ERectifyMode Mode { get; set; } = ERectifyMode.None;

    /// <summary>输出图宽（像素，0 = 按本张图的标签尺寸）。</summary>
    public int OutputWidth { get; set; }

    /// <summary>输出图高（像素，0 = 按本张图的标签尺寸）。</summary>
    public int OutputHeight { get; set; }

    /// <summary>输出图中标签四周保留的边距（像素）。</summary>
    public int Margin { get; set; } = 12;

    public ECylinderAxis Axis { get; set; } = ECylinderAxis.Vertical;

    /// <summary>
    /// 圆柱半径（原图像素，约等于图中瓶身宽度的一半）。0 = 按标签宽度估计（假设标签在视野中约占 ±60° 弧面）。
    /// </summary>
    public double CylinderRadius { get; set; }

    public RectifySettings Clone()
    {
        return (RectifySettings)MemberwiseClone();
    }
}
