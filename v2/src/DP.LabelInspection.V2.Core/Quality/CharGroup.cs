using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Quality;

/// <summary>由一个或多个连通域组成的字符。</summary>
internal sealed class CharGroup
{
    public List<Blob> Blobs { get; } = new();

    public ImageRect Bounds { get; set; }

    public int Area { get; set; }
}
