using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public sealed class JigsawRequest
{
    public double WidthMm { get; set; } = 120.0;
    public double HeightMm { get; set; } = 90.0;
    public int Rows { get; set; } = 4;
    public int Cols { get; set; } = 5;
    public double OffsetXMm { get; set; } = 0.0;
    public double OffsetYMm { get; set; } = 0.0;
    public double TabSizeRatio { get; set; } = 0.22;
    public int Seed { get; set; } = 42;
    public bool IncludeOuterBorder { get; set; } = true;
    public int CutSpeedMmMin { get; set; } = 240;
    public int CutPowerPct { get; set; } = 95;
    public int Passes { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed class MandalaPinRequest
{
    public double OuterRadiusMm { get; set; } = 70.0;
    public double CenterXMm { get; set; } = 80.0;
    public double CenterYMm { get; set; } = 80.0;
    public int PinCount { get; set; } = 2; // 2..6
    public double PinDiameterMm { get; set; } = 3.0;
    public double KerfMm { get; set; } = 0.1;
    public double PinRingRatio { get; set; } = 0.88;
    public int CutSpeedMmMin { get; set; } = 240;
    public int CutPowerPct { get; set; } = 95;
    public int MaxPwm { get; set; } = 1000;
}

public static class PuzzleAndMandalaGenerator
{
    public static string GenerateJigsawGCode(JigsawRequest req)
    {
        double w = Math.Clamp(req.WidthMm, 20.0, 1000.0);
        double h = Math.Clamp(req.HeightMm, 20.0, 1000.0);
        int rows = Math.Clamp(req.Rows, 2, 30);
        int cols = Math.Clamp(req.Cols, 2, 30);
        double tabR = Math.Clamp(req.TabSizeRatio, 0.12, 0.34);
        int speed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int sVal = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int passes = Math.Clamp(req.Passes, 1, 15);
        var rng = new Random(req.Seed);

        double cellW = w / cols;
        double cellH = h / rows;

        // Precompute random tab flips so horizontal and vertical cuts match deterministically across passes
        var hFlips = new double[rows - 1, cols];
        var vFlips = new double[rows, cols - 1];
        for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols; c++)
                hFlips[r, c] = rng.Next(2) == 0 ? 1.0 : -1.0;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols - 1; c++)
                vFlips[r, c] = rng.Next(2) == 0 ? 1.0 : -1.0;

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Jigsaw Puzzle ({0}x{1} = {2} peças, {3:0.#}x{4:0.#}mm) ===",
            cols, rows, cols * rows, w, h));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");
        sb.AppendLine($"F{speed}");

        for (int pass = 1; pass <= passes; pass++)
        {
            // Horizontal internal lines
            for (int r = 1; r < rows; r++)
            {
                double y = req.OffsetYMm + r * cellH;
                var linePts = new List<(double X, double Y)>();
                for (int c = 0; c < cols; c++)
                {
                    double x0 = req.OffsetXMm + c * cellW;
                    double x1 = x0 + cellW;
                    var seg = BuildJigsawEdge(x0, y, x1, y, tabR, hFlips[r - 1, c]);
                    if (linePts.Count > 0) linePts.AddRange(seg.Skip(1));
                    else linePts.AddRange(seg);
                }
                EmitPolyline(sb, linePts, sVal);
            }

            // Vertical internal lines
            for (int c = 1; c < cols; c++)
            {
                double x = req.OffsetXMm + c * cellW;
                var linePts = new List<(double X, double Y)>();
                for (int r = 0; r < rows; r++)
                {
                    double y0 = req.OffsetYMm + r * cellH;
                    double y1 = y0 + cellH;
                    var seg = BuildJigsawEdge(x, y0, x, y1, tabR, vFlips[r, c - 1]);
                    if (linePts.Count > 0) linePts.AddRange(seg.Skip(1));
                    else linePts.AddRange(seg);
                }
                EmitPolyline(sb, linePts, sVal);
            }

            if (req.IncludeOuterBorder)
            {
                var border = QuickShapesGenerator.BuildRoundedRect(req.OffsetXMm, req.OffsetYMm, w, h, 1.5);
                QuickShapesGenerator.EmitLoop(sb, border, speed, sVal, "M3");
            }
        }

        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M9");
        return sb.ToString();
    }

    public static string GenerateMandalaPinHolesGCode(MandalaPinRequest req)
    {
        double outerR = Math.Clamp(req.OuterRadiusMm, 10.0, 500.0);
        int pinCount = Math.Clamp(req.PinCount, 2, 6);
        double pinDia = Math.Clamp(req.PinDiameterMm, 1.0, 12.0);
        double kerf = Math.Clamp(req.KerfMm, 0.0, 0.5);
        double effectiveR = Math.Max(0.4, (pinDia - kerf) * 0.5);
        double ringR = outerR * Math.Clamp(req.PinRingRatio, 0.2, 0.98);
        int speed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int sVal = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Mandala Pinos-Guia ({0} furos, Ø{1:0.##}mm, kerf {2:0.##}mm) ===",
            pinCount, pinDia, kerf));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        for (int i = 0; i < pinCount; i++)
        {
            double angle = (i * 2.0 * Math.PI) / pinCount;
            double px = req.CenterXMm + ringR * Math.Cos(angle);
            double py = req.CenterYMm + ringR * Math.Sin(angle);
            var hole = QuickShapesGenerator.BuildCircle(px, py, effectiveR, 28);
            QuickShapesGenerator.EmitLoop(sb, hole, speed, sVal, "M3");
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    private static List<(double X, double Y)> BuildJigsawEdge(
        double x0, double y0, double x1, double y1, double tabRatio, double flipSign)
    {
        double dx = x1 - x0, dy = y1 - y0;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double ux = dx / len, uy = dy / len;
        double nx = -uy * flipSign, ny = ux * flipSign;
        double h = len * tabRatio;

        (double X, double Y) P(double t, double off) => (x0 + ux * (t * len) + nx * off, y0 + uy * (t * len) + ny * off);

        var pts = new List<(double X, double Y)> { P(0.0, 0.0), P(0.36, 0.0) };
        // Smooth cubic-sampled mushroom tab
        AppendCubic(pts, P(0.36, 0.0), P(0.45, 0.05 * h), P(0.33, 0.55 * h), P(0.38, 0.85 * h), 6);
        AppendCubic(pts, P(0.38, 0.85 * h), P(0.43, 1.15 * h), P(0.57, 1.15 * h), P(0.62, 0.85 * h), 7);
        AppendCubic(pts, P(0.62, 0.85 * h), P(0.67, 0.55 * h), P(0.55, 0.05 * h), P(0.64, 0.0), 6);
        pts.Add(P(1.0, 0.0));
        return pts;
    }

    private static void AppendCubic(
        List<(double X, double Y)> pts,
        (double X, double Y) p0,
        (double X, double Y) p1,
        (double X, double Y) p2,
        (double X, double Y) p3,
        int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            double x = mt * mt * mt * p0.X + 3 * mt * mt * t * p1.X + 3 * mt * t * t * p2.X + t * t * t * p3.X;
            double y = mt * mt * mt * p0.Y + 3 * mt * mt * t * p1.Y + 3 * mt * t * t * p2.Y + t * t * t * p3.Y;
            pts.Add((x, y));
        }
    }

    private static void EmitPolyline(StringBuilder sb, IReadOnlyList<(double X, double Y)> pts, int sVal)
    {
        if (pts.Count < 2) return;
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", pts[0].X, pts[0].Y));
        sb.AppendLine($"M3 S{sVal}");
        for (int i = 1; i < pts.Count; i++)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", pts[i].X, pts[i].Y));
        sb.AppendLine("M5 S0");
    }
}
