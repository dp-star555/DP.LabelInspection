using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Tests.TestSupport;

internal sealed class StandardLayout
{
    public ImageRect Barcode { get; set; }

    public ImageRect Hri { get; set; }

    public ImageRect Qr { get; set; }

    public ImageRect Line1 { get; set; }

    public ImageRect Line2 { get; set; }
}
