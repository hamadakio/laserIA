using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace LaserIA.Cam.Raster;

public sealed class RasterJobRequest
{
    public RasterToolMode Tool { get; set; } = RasterToolMode.Line2Line;
    public DitheringAlgorithm Dithering { get; set; } = DitheringAlgorithm.FloydSteinberg;
    public double QualityLinesPerMm { get; set; } = 8.0;
    public int SpeedMmMin { get; set; } = 3500;
    public int VectorBorderSpeedMmMin { get; set; } = 1200;
    public int MinPowerPct { get; set; } = 0;
    public int MaxPowerPct { get; set; } = 45;
    public string LaserMode { get; set; } = "M4";
    public double WidthMm { get; set; } = 80.0;
    public double HeightMm { get; set; } = 0.0; // 0 = preserve aspect ratio
    public double OffsetXMm { get; set; } = 0.0;
    public double OffsetYMm { get; set; } = 0.0;
    public int MaxPwm { get; set; } = 1000;
    public int Passes { get; set; } = 1;
    public double ZStepMm { get; set; } = 0.0;
    public bool AirAssist { get; set; } = false;
    public bool CrossHatch { get; set; } = false;
    public PhotoStudioOptions PhotoOptions { get; set; } = new();
}

public sealed record RasterBuildResult(
    string GCode,
    double WidthMm,
    double HeightMm,
    int LineCount);

public static class RasterGCodeGenerator
{
    public static RasterBuildResult Generate(byte[] imageBytes, RasterJobRequest req)
    {
        req.PhotoOptions.ValidateAndClamp();
        double quality = Math.Clamp(req.QualityLinesPerMm, 1.0, 20.0);
        int speed = Math.Clamp(req.SpeedMmMin, 50, 25000);
        int minPct = Math.Clamp(req.MinPowerPct, 0, 100);
        int maxPct = Math.Clamp(req.MaxPowerPct, 1, 100);
        if (minPct > maxPct) minPct = maxPct;
        string laserMode = string.Equals(req.LaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase) ? "M3" : "M4";
        int maxPwm = Math.Max(1, req.MaxPwm);

        using var gray = PhotoStudioProcessor.ProcessToGrayscale(imageBytes, req.PhotoOptions);
        double aspect = gray.Height / (double)Math.Max(1, gray.Width);
        double targetW;
        double targetH;
        if (req.WidthMm > 0 && req.HeightMm > 0)
        {
            targetW = Math.Clamp(req.WidthMm, 2.0, 2000.0);
            targetH = Math.Clamp(req.HeightMm, 2.0, 2000.0);
        }
        else if (req.HeightMm > 0)
        {
            targetH = Math.Clamp(req.HeightMm, 2.0, 2000.0);
            targetW = Math.Clamp(Math.Round(targetH / Math.Max(1e-4, aspect), 2), 2.0, 2000.0);
        }
        else
        {
            targetW = Math.Clamp(req.WidthMm > 0 ? req.WidthMm : 80.0, 2.0, 2000.0);
            targetH = Math.Clamp(Math.Round(targetW * aspect, 2), 2.0, 2000.0);
        }

        int pxW = Math.Clamp((int)Math.Round(targetW * quality), 8, 4000);
        int pxH = Math.Clamp((int)Math.Round(targetH * quality), 8, 4000);

        if (req.Tool is RasterToolMode.Vectorize or RasterToolMode.Centerline)
        {
            // Cap trace resolution for clean vector output
            pxW = Math.Clamp(pxW, 32, 900);
            pxH = Math.Clamp((int)Math.Round(pxW * (targetH / targetW)), 32, 900);
        }

        gray.Mutate(x => x.Resize(pxW, pxH));

        int minS = (int)Math.Round((minPct / 100.0) * maxPwm);
        int maxS = (int)Math.Round((maxPct / 100.0) * maxPwm);
        int passes = Math.Clamp(req.Passes, 1, 20);
        double zStep = double.IsNaN(req.ZStepMm) || double.IsInfinity(req.ZStepMm) ? 0.0 : Math.Clamp(req.ZStepMm, 0.0, 10.0);

        var sb = new StringBuilder();
        sb.AppendLine("; === LaserIA Raster CAM ===");
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; Modo: {0} | Dim: {1:0.##}x{2:0.##} mm | Qual: {3:0.#} L/mm | Vel: {4} mm/min | Passes: {5}{6}",
            req.Tool, targetW, targetH, quality, speed, passes, req.CrossHatch ? " (CrossHatch)" : string.Empty));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        if (req.AirAssist) sb.AppendLine("M8");
        sb.AppendLine($"{laserMode} S0");

        // Precompute traced vectors or dithering grid once across all passes
        List<List<(double X, double Y)>>? vectorLoops = null;
        bool[,]? ditherBits = null;
        if (req.Tool == RasterToolMode.Vectorize)
            vectorLoops = PotraceTracer.TraceContours(gray, 128, 0.7);
        else if (req.Tool == RasterToolMode.Centerline)
            vectorLoops = CenterlineTracer.TraceCenterlines(gray, 128);
        else if (req.Tool == RasterToolMode.Dithering)
            ditherBits = DitheringEngine.Apply(gray, req.Dithering);

        double curZ = 0.0;
        for (int pass = 1; pass <= passes; pass++)
        {
            if (passes > 1)
                sb.AppendLine($"; --- Passada {pass}/{passes} ---");

            if (pass > 1 && zStep > 0)
            {
                curZ += zStep;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 Z-{0:0.###}", curZ));
            }

            bool verticalPass = req.CrossHatch && (pass % 2 == 0);
            if (req.Tool is RasterToolMode.Vectorize or RasterToolMode.Centerline)
            {
                EmitPolylines(sb, vectorLoops!, pxW, pxH, targetW, targetH, req.OffsetXMm, req.OffsetYMm, speed, maxS, laserMode);
            }
            else if (req.Tool == RasterToolMode.Dithering)
            {
                if (verticalPass)
                    EmitDitheredVerticalScanlines(sb, ditherBits!, pxW, pxH, targetW, targetH, req.OffsetXMm, req.OffsetYMm, speed, maxS, laserMode);
                else
                    EmitDitheredScanlines(sb, ditherBits!, pxW, pxH, targetW, targetH, req.OffsetXMm, req.OffsetYMm, speed, maxS, laserMode);
            }
            else
            {
                if (verticalPass)
                    EmitGrayscaleVerticalScanlines(sb, gray, targetW, targetH, req.OffsetXMm, req.OffsetYMm, speed, minS, maxS, laserMode);
                else
                    EmitGrayscaleScanlines(sb, gray, targetW, targetH, req.OffsetXMm, req.OffsetYMm, speed, minS, maxS, laserMode);
            }
        }

        sb.AppendLine("M5 S0");
        if (zStep > 0 && curZ > 0)
            sb.AppendLine("G0 Z0");
        if (req.AirAssist) sb.AppendLine("M9");
        var gcode = sb.ToString();
        int lineCount = gcode.Count(c => c == '\n') + 1;
        return new RasterBuildResult(gcode, targetW, targetH, lineCount);
    }

    private static void EmitPolylines(
        StringBuilder sb,
        List<List<(double X, double Y)>> polylines,
        int pxW, int pxH,
        double targetW, double targetH,
        double offX, double offY,
        int speed, int sVal, string laserMode)
    {
        double sx = targetW / pxW;
        double sy = targetH / pxH;
        sb.AppendLine($"F{speed}");

        foreach (var poly in polylines)
        {
            if (poly.Count < 2) continue;
            var p0 = poly[0];
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", offX + p0.X * sx, offY + p0.Y * sy));
            sb.AppendLine($"{laserMode} S{sVal}");
            for (int i = 1; i < poly.Count; i++)
            {
                var pt = poly[i];
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", offX + pt.X * sx, offY + pt.Y * sy));
            }
            sb.AppendLine("M5 S0");
        }
    }

    private static void EmitDitheredScanlines(
        StringBuilder sb,
        bool[,] bits,
        int w, int h,
        double targetW, double targetH,
        double offX, double offY,
        int speed, int maxS, string laserMode)
    {
        double stepX = targetW / w;
        double stepY = targetH / h;
        sb.AppendLine($"F{speed}");

        for (int rowIdx = 0; rowIdx < h; rowIdx++)
        {
            int imgY = h - 1 - rowIdx; // bottom-to-top in Y+ bed coordinates
            double yMm = offY + (rowIdx + 0.5) * stepY;
            bool leftToRight = (rowIdx & 1) == 0;

            int x = leftToRight ? 0 : w - 1;
            int dir = leftToRight ? 1 : -1;

            while (x >= 0 && x < w)
            {
                if (!bits[imgY, x]) { x += dir; continue; }

                int startX = x;
                while (x >= 0 && x < w && bits[imgY, x])
                    x += dir;
                int endX = x; // exclusive

                double x1 = offX + (leftToRight ? startX * stepX : (startX + 1) * stepX);
                double x2 = offX + (leftToRight ? endX * stepX : (endX + 1) * stepX);

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", x1, yMm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} S{1}", x2, maxS));
            }
        }
    }

    private static void EmitGrayscaleScanlines(
        StringBuilder sb,
        Image<L8> gray,
        double targetW, double targetH,
        double offX, double offY,
        int speed, int minS, int maxS, string laserMode)
    {
        int w = gray.Width;
        int h = gray.Height;
        double stepX = targetW / w;
        double stepY = targetH / h;

        var pixels = new byte[h, w];
        gray.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                    pixels[y, x] = row[x].PackedValue;
            }
        });

        sb.AppendLine($"F{speed}");
        const int whiteThreshold = 250;

        for (int rowIdx = 0; rowIdx < h; rowIdx++)
        {
            int imgY = h - 1 - rowIdx;
            double yMm = offY + (rowIdx + 0.5) * stepY;
            bool leftToRight = (rowIdx & 1) == 0;

            // Find burning span in row
            int firstBurn = -1, lastBurn = -1;
            for (int c = 0; c < w; c++)
            {
                if (pixels[imgY, c] < whiteThreshold)
                {
                    if (firstBurn < 0) firstBurn = c;
                    lastBurn = c;
                }
            }
            if (firstBurn < 0) continue;

            int x = leftToRight ? firstBurn : lastBurn;
            int endBound = leftToRight ? lastBurn + 1 : firstBurn - 1;
            int dir = leftToRight ? 1 : -1;

            double startMm = offX + (leftToRight ? firstBurn * stepX : (lastBurn + 1) * stepX);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", startMm, yMm));

            while (x != endBound)
            {
                byte lum = pixels[imgY, x];
                int sVal = lum >= whiteThreshold
                    ? 0
                    : minS + (int)Math.Round(((255 - lum) / 255.0) * (maxS - minS));

                int runStart = x;
                while (x != endBound)
                {
                    byte nextLum = pixels[imgY, x];
                    int nextS = nextLum >= whiteThreshold
                        ? 0
                        : minS + (int)Math.Round(((255 - nextLum) / 255.0) * (maxS - minS));
                    if ((nextS == 0) != (sVal == 0) || Math.Abs(nextS - sVal) > Math.Max(4, maxS / 40))
                        break;
                    x += dir;
                }

                if (sVal == 0)
                {
                    double jumpX = offX + (leftToRight ? x * stepX : (x + 1) * stepX);
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} S0", jumpX));
                }
                else
                {
                    double segEndX = offX + (leftToRight ? x * stepX : (x + 1) * stepX);
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} S{1}", segEndX, sVal));
                }
            }
        }
    }

    private static void EmitDitheredVerticalScanlines(
        StringBuilder sb,
        bool[,] bits,
        int w, int h,
        double targetW, double targetH,
        double offX, double offY,
        int speed, int maxS, string laserMode)
    {
        double stepX = targetW / w;
        double stepY = targetH / h;
        sb.AppendLine($"F{speed}");

        for (int colIdx = 0; colIdx < w; colIdx++)
        {
            double xMm = offX + (colIdx + 0.5) * stepX;
            bool bottomToTop = (colIdx & 1) == 0;

            int row = bottomToTop ? 0 : h - 1;
            int dir = bottomToTop ? 1 : -1;

            while (row >= 0 && row < h)
            {
                int imgY = h - 1 - row;
                if (!bits[imgY, colIdx]) { row += dir; continue; }

                int startRow = row;
                while (row >= 0 && row < h && bits[h - 1 - row, colIdx])
                    row += dir;
                int endRow = row;

                double y1 = offY + (bottomToTop ? startRow * stepY : (startRow + 1) * stepY);
                double y2 = offY + (bottomToTop ? endRow * stepY : (endRow + 1) * stepY);

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", xMm, y1));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###} S{1}", y2, maxS));
            }
        }
    }

    private static void EmitGrayscaleVerticalScanlines(
        StringBuilder sb,
        Image<L8> gray,
        double targetW, double targetH,
        double offX, double offY,
        int speed, int minS, int maxS, string laserMode)
    {
        int w = gray.Width;
        int h = gray.Height;
        double stepX = targetW / w;
        double stepY = targetH / h;

        var pixels = new byte[h, w];
        gray.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                    pixels[y, x] = row[x].PackedValue;
            }
        });

        sb.AppendLine($"F{speed}");
        const int whiteThreshold = 250;

        for (int colIdx = 0; colIdx < w; colIdx++)
        {
            double xMm = offX + (colIdx + 0.5) * stepX;
            bool bottomToTop = (colIdx & 1) == 0;

            int firstBurn = -1, lastBurn = -1;
            for (int rowIdx = 0; rowIdx < h; rowIdx++)
            {
                if (pixels[h - 1 - rowIdx, colIdx] < whiteThreshold)
                {
                    if (firstBurn < 0) firstBurn = rowIdx;
                    lastBurn = rowIdx;
                }
            }
            if (firstBurn < 0) continue;

            int row = bottomToTop ? firstBurn : lastBurn;
            int endBound = bottomToTop ? lastBurn + 1 : firstBurn - 1;
            int dir = bottomToTop ? 1 : -1;

            double startMm = offY + (bottomToTop ? firstBurn * stepY : (lastBurn + 1) * stepY);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", xMm, startMm));

            while (row != endBound)
            {
                byte lum = pixels[h - 1 - row, colIdx];
                int sVal = lum >= whiteThreshold
                    ? 0
                    : minS + (int)Math.Round(((255 - lum) / 255.0) * (maxS - minS));

                while (row != endBound)
                {
                    byte nextLum = pixels[h - 1 - row, colIdx];
                    int nextS = nextLum >= whiteThreshold
                        ? 0
                        : minS + (int)Math.Round(((255 - nextLum) / 255.0) * (maxS - minS));
                    if ((nextS == 0) != (sVal == 0) || Math.Abs(nextS - sVal) > Math.Max(4, maxS / 40))
                        break;
                    row += dir;
                }

                double segEndY = offY + (bottomToTop ? row * stepY : (row + 1) * stepY);
                if (sVal == 0)
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 Y{0:0.###} S0", segEndY));
                else
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###} S{1}", segEndY, sVal));
            }
        }
    }
}
