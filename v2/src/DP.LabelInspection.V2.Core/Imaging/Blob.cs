namespace DP.LabelInspection.V2.Imaging;

/// <summary>连通域统计。</summary>
public sealed class Blob
{
    public int Label { get; init; }

    public int Area { get; set; }

    public ImageRect Bounds { get; set; }

    public double SumX { get; set; }

    public double SumY { get; set; }

    public double CentroidX
    {
        get { return Area == 0 ? 0 : SumX / Area; }
    }

    public double CentroidY
    {
        get { return Area == 0 ? 0 : SumY / Area; }
    }

    /// <summary>面积 / 外接框面积。</summary>
    public double FillRatio
    {
        get { return Bounds.Area == 0 ? 0 : (double)Area / Bounds.Area; }
    }
}
