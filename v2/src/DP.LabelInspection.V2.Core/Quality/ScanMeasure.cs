namespace DP.LabelInspection.V2.Quality;

/// <summary>单条扫描线的测量值与参数等级。</summary>
internal sealed class ScanMeasure
{
    public double Rmax { get; set; }

    public double Rmin { get; set; }

    public double Sc { get; set; }

    public double EcMin { get; set; }

    public double Mod { get; set; }

    public double Defects { get; set; }

    public double? Decodability { get; set; }

    public double X { get; set; }

    /// <summary>首条左边缘到末条右边缘的宽度（像素，扫描方向）。</summary>
    public double SymbolWidth { get; set; }

    /// <summary>最窄的条/空宽度（像素）。</summary>
    public double NarrowestElement { get; set; }

    public double Growth { get; set; }

    public double QuietZoneModules { get; set; }

    public double RminGrade { get; set; }

    public double ScGrade { get; set; }

    public double EcGrade { get; set; }

    public double ModGrade { get; set; }

    public double DefGrade { get; set; }

    public double? DecGrade { get; set; }

    public double? QzGrade { get; set; }

    public double ScanGrade { get; set; }
}
