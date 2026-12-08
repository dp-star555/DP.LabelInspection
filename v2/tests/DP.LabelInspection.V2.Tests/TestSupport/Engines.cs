using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.ZXing;

namespace DP.LabelInspection.V2.Tests.TestSupport;

internal static class TestEngines
{
    public static InspectionEngines Create(ITextRecognizer? recognizer = null)
    {
        return new InspectionEngines { BarcodeReader = new ZxingBarcodeReader(), TextRecognizer = recognizer ?? new FontRecognizer() };
    }
}
