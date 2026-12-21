using System.Globalization;
using System.Text;
using LaserIA.Cam.Vector;

namespace LaserIA.Cam.Raster;

public enum StampRampProfile
{
    Linear = 0,
    Parabolic = 1
}

public sealed class StampRampRequest
{
    public double WidthMm { get; set; } = 45.0;
    public double HeightMm { get; set; } = 0.0; // 0 = auto aspect
    public double QualityLinesPerMm { get; set; } = 10.0;
    public double RampWidthMm { get; set; } = 1.5;
    public StampRampProfile RampProfile { get; set; } = StampRampProfile.Parabolic;
    public bool InvertArtwork { get; set; } = true;
    public bool MirrorHorizontal { get; set; } = true;
    public int MinPowerPct { get; set; } = 0;
    public int MaxPowerPct { get; set; } = 90;
    public int SpeedMmMin { get; set; } = 1800;
    public int Passes { get; set; } = 2;
    public bool IncludeCutAround { get; set; } = true;
    public double CutMarginMm { get; set; } = 2.0;
    public int CutSpeedMmMin { get; set; } = 240;
    public int CutPowerPct { get; set; } = 95;
    public int CutPasses { get; set; } = 2;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record StampRampResult(
    string GCode,
    double WidthMm,
    double HeightMm,
    byte[] PreviewPngBytes);

public static class StampRampGenerator
{
    public static StampRampResult Generate(byte[] imageBytes, StampRampRequest req)
    {
        var opts = new PhotoStudioOptions
        {
            FlipHorizontal = req.MirrorHorizontal,
            Invert = req.InvertArtwork,
            AutoTrimMargins = false
        };
        var gray = PhotoStudioProcessor.ProcessToGrayscale(imageBytes, opts);
        return GenerateFromGrayscale(gray, req);
    }

    public static StampRampResult GenerateFromGrayscale(GrayscaleImage input, StampRampRequest req)
    {
        double quality = Math.Clamp(req.QualityLinesPerMm, 2.0, 20.0);
        double rampMm = Math.Clamp(req.RampWidthMm, 0.3, 6.0);
        double aspect = input.Height / (double)Math.Max(1, input.Width);
        double targetW = Math.Clamp(req.WidthMm > 0 ? req.WidthMm : 45.0, 5.0, 300.0);
        double targetH = req.HeightMm > 0 ? Math.Clamp(req.HeightMm, 5.0, 300.0) : Math.Round(targetW * aspect, 2);

        int pxW = Math.Clamp((int)Math.Round(targetW * quality), 8, 2000);
        int pxH = Math.Clamp((int)Math.Round(targetH * quality), 8, 2000);
        var src = input.Resize(pxW, pxH);

        // Compute exact 2D Euclidean distance transform (in pixels) to nearest raised relief pixel (bright >= 128)
        double[] distPx = ComputeDistanceTransformToBright(src, 128);
        double pxPerMm = pxW / targetW;
        double rampPx = Math.Max(1.0, rampMm * pxPerMm);

        // Build shoulder/ramp grayscale image: white (255) = untouched raised letter, black (0) = deep carved background
        var ramped = new GrayscaleImage(pxW, pxH);
        for (int i = 0; i < pxW * pxH; i++)
        {
            if (src.Pixels[i] >= 128)
            {
                ramped.Pixels[i] = 255; // raised stamp surface stays untouched
            }
            else
            {
                double t = Math.Clamp(distPx[i] / rampPx, 0.0, 1.0);
                // Parabolic shoulder ramps gently near raised edges to build strong pyramidal support walls
                double depth = req.RampProfile == StampRampProfile.Parabolic
                    ? t * t
                    : t;
                ramped.Pixels[i] = (byte)Math.Clamp((int)Math.Round(255.0 * (1.0 - depth)), 0, 255);
            }
        }

        int speed = Math.Clamp(req.SpeedMmMin, 100, 15000);
        int maxPwm = Math.Max(1, req.MaxPwm);
        int minS = (int)Math.Round((Math.Clamp(req.MinPowerPct, 0, 100) / 100.0) * maxPwm);
        int maxS = (int)Math.Round((Math.Clamp(req.MaxPowerPct, 1, 100) / 100.0) * maxPwm);
        int passes = Math.Clamp(req.Passes, 1, 12);

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Stamp Ramp Mode (Carimbo | Rampa {0:0.##}mm {1} | Espelhado={2}) ===",
            rampMm, req.RampProfile, req.MirrorHorizontal));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");

        double stepX = targetW / pxW;
        double stepY = targetH / pxH;
        sb.AppendLine($"F{speed}");

        for (int pass = 1; pass <= passes; pass++)
        {
            if (passes > 1) sb.AppendLine($"; --- Passada Rampa {pass}/{passes} ---");
            for (int rowIdx = 0; rowIdx < pxH; rowIdx++)
            {
                int imgY = pxH - 1 - rowIdx;
                double yMm = (rowIdx + 0.5) * stepY;
                bool ltr = (rowIdx & 1) == 0;

                int x = ltr ? 0 : pxW - 1;
                int end = ltr ? pxW : -1;
                int dir = ltr ? 1 : -1;

                bool burning = false;
                int activeS = -1;
                while (x != end)
                {
                    byte lum = ramped[x, imgY];
                    if (lum >= 250)
                    {
                        if (burning)
                        {
                            double xEnd = ltr ? x * stepX : (x + 1) * stepX;
                            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} S{1}", xEnd, activeS));
                            sb.AppendLine("M5 S0");
                            burning = false;
                            activeS = -1;
                        }
                        x += dir;
                        continue;
                    }

                    int sVal = (int)Math.Round(minS + ((255 - lum) / 255.0) * (maxS - minS));
                    sVal = Math.Clamp(sVal, 1, maxPwm);
                    double segStart = ltr ? x * stepX : (x + 1) * stepX;

                    if (!burning)
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", segStart, yMm));
                        sb.AppendLine($"M4 S{sVal}");
                        burning = true;
                        activeS = sVal;
                    }
                    else if (Math.Abs(sVal - activeS) >= 12)
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} S{1}", segStart, activeS));
                        activeS = sVal;
                    }
                    x += dir;
                }

                if (burning)
                {
                    double xEnd = ltr ? targetW : 0.0;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} S{1}", xEnd, activeS));
                    sb.AppendLine("M5 S0");
                }
            }
        }

        if (req.IncludeCutAround)
        {
            double m = Math.Clamp(req.CutMarginMm, 0.5, 20.0);
            int cutS = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * maxPwm);
            var border = QuickShapesGenerator.BuildRoundedRect(-m, -m, targetW + m * 2, targetH + m * 2, Math.Min(2.0, m));
            for (int cp = 0; cp < Math.Clamp(req.CutPasses, 1, 10); cp++)
                QuickShapesGenerator.EmitLoop(sb, border, Math.Clamp(req.CutSpeedMmMin, 20, 10000), cutS, "M3");
        }

        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M9");

        return new StampRampResult(sb.ToString(), targetW, targetH, ramped.EncodePng());
    }

    private static double[] ComputeDistanceTransformToBright(GrayscaleImage img, byte threshold)
    {
        int w = img.Width, h = img.Height;
        const double Inf = 1e12;
        var grid = new double[w * h];
        for (int i = 0; i < grid.Length; i++)
            grid[i] = img.Pixels[i] >= threshold ? 0.0 : Inf;

        // 1D squared Euclidean distance transform per column (Felzenszwalb-Huttenlocher)
        var f = new double[Math.Max(w, h)];
        var d = new double[Math.Max(w, h)];
        var v = new int[Math.Max(w, h)];
        var z = new double[Math.Max(w, h) + 1];

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) f[y] = grid[y * w + x];
            Edt1D(f, h, d, v, z);
            for (int y = 0; y < h; y++) grid[y * w + x] = d[y];
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++) f[x] = grid[y * w + x];
            Edt1D(f, w, d, v, z);
            for (int x = 0; x < w; x++) grid[y * w + x] = Math.Sqrt(Math.Max(0.0, d[x]));
        }

        return grid;
    }

    private static void Edt1D(double[] f, int n, double[] d, int[] v, double[] z)
    {
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;

        for (int q = 1; q < n; q++)
        {
            double s;
            while (true)
            {
                int r = v[k];
                s = ((f[q] + q * q) - (f[r] + r * r)) / (2.0 * (q - r));
                if (s > z[k] || k == 0) break;
                k--;
            }
            if (s <= z[k])
            {
                v[0] = q;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
            }
            else
            {
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = double.PositiveInfinity;
            }
        }

        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            int r = v[k];
            d[q] = (q - r) * (q - r) + f[r];
        }
    }
}
