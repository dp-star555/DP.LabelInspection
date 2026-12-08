using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>CIE L*a*b*（D65）。</summary>
public readonly record struct LabColor(double L, double A, double B)
{
    /// <summary>彩度 C*ab。</summary>
    public double Chroma
    {
        get { return Math.Sqrt(A * A + B * B); }
    }

    public override string ToString()
    {
        return $"L {L:F1}  a {A:F1}  b {B:F1}";
    }
}

/// <summary>颜色换算：sRGB → Lab（D65）与 CIEDE2000 色差。</summary>
public static class ColorScience
{
    private static readonly double[] Linear = BuildLinear();

    private static double[] BuildLinear()
    {
        var t = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            t[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return t;
    }

    /// <summary>sRGB 0–255（可为白平衡后的小数值，超出范围会被截断）→ Lab。</summary>
    public static LabColor ToLab(double r, double g, double b)
    {
        double R = Lin(r);
        double G = Lin(g);
        double B = Lin(b);
        double x = (0.4124564 * R + 0.3575761 * G + 0.1804375 * B) / 0.95047;
        double y = 0.2126729 * R + 0.7151522 * G + 0.0721750 * B;
        double z = (0.0193339 * R + 0.1191920 * G + 0.9503041 * B) / 1.08883;
        double fx = F(x);
        double fy = F(y);
        double fz = F(z);
        return new LabColor(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static double Lin(double v)
    {
        v = Math.Clamp(v, 0, 255);
        int i = (int)v;
        if (i >= 255)
        {
            return Linear[255];
        }

        double f = v - i;
        return Linear[i] * (1 - f) + Linear[i + 1] * f;
    }

    private static double F(double t)
    {
        const double e = 216.0 / 24389;
        const double k = 24389.0 / 27;
        return t > e ? Math.Cbrt(t) : (k * t + 16) / 116;
    }

    /// <summary>CIE76 色差（欧氏距离），只用于快速分类像素。</summary>
    public static double DeltaE76(LabColor p, LabColor q)
    {
        double dl = p.L - q.L;
        double da = p.A - q.A;
        double db = p.B - q.B;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    /// <summary>CIEDE2000 色差（kL = kC = kH = 1）：与人眼感受一致性最好，判定用它。</summary>
    public static double DeltaE2000(LabColor c1, LabColor c2)
    {
        double C1 = c1.Chroma;
        double C2 = c2.Chroma;
        double Cm = (C1 + C2) / 2;
        double Cm7 = Math.Pow(Cm, 7);
        double G = 0.5 * (1 - Math.Sqrt(Cm7 / (Cm7 + Math.Pow(25, 7))));
        double a1 = (1 + G) * c1.A;
        double a2 = (1 + G) * c2.A;
        double C1p = Math.Sqrt(a1 * a1 + c1.B * c1.B);
        double C2p = Math.Sqrt(a2 * a2 + c2.B * c2.B);
        double h1 = Hue(c1.B, a1);
        double h2 = Hue(c2.B, a2);
        double dL = c2.L - c1.L;
        double dC = C2p - C1p;
        double dh = 0;
        if (C1p * C2p != 0)
        {
            dh = h2 - h1;
            if (dh > 180)
            {
                dh -= 360;
            }
            else if (dh < -180)
            {
                dh += 360;
            }
        }

        double dH = 2 * Math.Sqrt(C1p * C2p) * Math.Sin(Rad(dh / 2));
        double Lm = (c1.L + c2.L) / 2;
        double Cpm = (C1p + C2p) / 2;
        double hm = h1 + h2;
        if (C1p * C2p != 0)
        {
            hm = Math.Abs(h1 - h2) <= 180 ? (h1 + h2) / 2 : (h1 + h2 + (h1 + h2 < 360 ? 360 : -360)) / 2;
        }

        double T = 1 - 0.17 * Math.Cos(Rad(hm - 30)) + 0.24 * Math.Cos(Rad(2 * hm)) + 0.32 * Math.Cos(Rad(3 * hm + 6)) - 0.20 * Math.Cos(Rad(4 * hm - 63));
        double dTheta = 30 * Math.Exp(-Math.Pow((hm - 275) / 25, 2));
        double Cpm7 = Math.Pow(Cpm, 7);
        double Rc = 2 * Math.Sqrt(Cpm7 / (Cpm7 + Math.Pow(25, 7)));
        double Sl = 1 + 0.015 * Math.Pow(Lm - 50, 2) / Math.Sqrt(20 + Math.Pow(Lm - 50, 2));
        double Sc = 1 + 0.045 * Cpm;
        double Sh = 1 + 0.015 * Cpm * T;
        double Rt = -Math.Sin(Rad(2 * dTheta)) * Rc;
        double l = dL / Sl;
        double c = dC / Sc;
        double h = dH / Sh;
        return Math.Sqrt(l * l + c * c + h * h + Rt * c * h);
    }

    private static double Hue(double b, double a)
    {
        if (a == 0 && b == 0)
        {
            return 0;
        }

        double h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }

    private static double Rad(double deg)
    {
        return deg * Math.PI / 180;
    }
}
