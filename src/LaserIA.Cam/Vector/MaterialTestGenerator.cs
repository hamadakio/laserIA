using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public sealed class MaterialTestRequest
{
    public string Title { get; set; } = "TESTE MATERIAL";
    public string Mode { get; set; } = "Fill"; // Fill | Line
    public int Columns { get; set; } = 5;
    public int Rows { get; set; } = 5;
    public int MinSpeed { get; set; } = 500;
    public int MaxSpeed { get; set; } = 4000;
    public int MinPowerPct { get; set; } = 10;
    public int MaxPowerPct { get; set; } = 100;
    public double BoxSizeMm { get; set; } = 7.0;
    public double SpacingMm { get; set; } = 2.5;
    public double FillIntervalMm { get; set; } = 0.2;
    public int Passes { get; set; } = 1;
    public int MaxPwm { get; set; } = 1000;
    public string LaserMode { get; set; } = "M4";
}

public static class MaterialTestGenerator
{
    public static string GenerateTestGridGCode(MaterialTestRequest req)
    {
        int cols = Math.Clamp(req.Columns, 2, 10);
        int rows = Math.Clamp(req.Rows, 2, 10);
        int minSpeed = Math.Clamp(req.MinSpeed, 20, 20000);
        int maxSpeed = Math.Max(minSpeed + 10, Math.Clamp(req.MaxSpeed, 30, 20000));
        int minP = Math.Clamp(req.MinPowerPct, 1, 100);
        int maxP = Math.Max(minP, Math.Clamp(req.MaxPowerPct, 1, 100));
        double box = Math.Clamp(req.BoxSizeMm, 3.0, 25.0);
        double space = Math.Clamp(req.SpacingMm, 1.0, 15.0);
        int maxPwm = Math.Max(1, req.MaxPwm);
        string laserMode = string.Equals(req.LaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase) ? "M3" : "M4";
        bool isFill = !string.Equals(req.Mode?.Trim(), "Line", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA Material Test Grid ({cols}x{rows} {req.Mode}) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        double originX = 16.0;
        double originY = 12.0;
        double speedStep = (maxSpeed - minSpeed) / (double)(cols - 1);
        double powerStep = (maxP - minP) / (double)(rows - 1);

        int labelS = (int)Math.Round(0.35 * maxPwm);
        double totalW = cols * (box + space);
        double totalH = rows * (box + space);

        if (!string.IsNullOrWhiteSpace(req.Title))
            HersheyFontEngine.AppendTextGCode(sb, req.Title.ToUpperInvariant(), originX + totalW * 0.45, originY + totalH + 5.0, 4.5, 1800, labelS, "M3");

        for (int c = 0; c < cols; c++)
        {
            int sp = (int)Math.Round(minSpeed + c * speedStep);
            double cx = originX + c * (box + space) + box * 0.5;
            HersheyFontEngine.AppendTextGCode(sb, sp.ToString(CultureInfo.InvariantCulture), cx, originY - 5.0, 2.8, 1800, labelS, "M3");
        }

        for (int r = 0; r < rows; r++)
        {
            int pPct = (int)Math.Round(minP + r * powerStep);
            double cy = originY + r * (box + space) + box * 0.5;
            HersheyFontEngine.AppendTextGCode(sb, $"{pPct}%", originX - 7.5, cy, 2.8, 1800, labelS, "M3");
        }

        for (int pass = 1; pass <= Math.Clamp(req.Passes, 1, 10); pass++)
        {
            for (int r = 0; r < rows; r++)
            {
                int pPct = (int)Math.Round(minP + r * powerStep);
                int sVal = (int)Math.Round((pPct / 100.0) * maxPwm);
                double y0 = originY + r * (box + space);

                for (int c = 0; c < cols; c++)
                {
                    int sp = (int)Math.Round(minSpeed + c * speedStep);
                    double x0 = originX + c * (box + space);

                    if (isFill)
                    {
                        double pitch = Math.Clamp(req.FillIntervalMm, 0.08, 1.0);
                        sb.AppendLine($"F{sp}");
                        bool ltr = true;
                        for (double y = y0; y <= y0 + box + 1e-4; y += pitch)
                        {
                            double sx = ltr ? x0 : x0 + box;
                            double ex = ltr ? x0 + box : x0;
                            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", sx, y));
                            sb.AppendLine($"{laserMode} S{sVal}");
                            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", ex));
                            sb.AppendLine("M5 S0");
                            ltr = !ltr;
                        }
                    }
                    else
                    {
                        var rect = QuickShapesGenerator.BuildRoundedRect(x0, y0, box, box, 0);
                        QuickShapesGenerator.EmitLoop(sb, rect, sp, sVal, laserMode);
                    }
                }
            }
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    public static string GenerateCuttingTestGCode(int minSpeed, int maxSpeed, int steps, int powerPct, int passes, int maxPwm = 1000)
    {
        steps = Math.Clamp(steps, 2, 12);
        int sVal = (int)Math.Round((Math.Clamp(powerPct, 1, 100) / 100.0) * Math.Max(1, maxPwm));
        var sb = new StringBuilder();
        sb.AppendLine("; === LaserIA Cutting Test ===");
        sb.AppendLine("G90\nG21\nM8\nM5 S0");

        double speedStep = (maxSpeed - minSpeed) / (double)(steps - 1);
        for (int i = 0; i < steps; i++)
        {
            int sp = (int)Math.Round(minSpeed + i * speedStep);
            double x0 = 5 + i * 16.0;
            HersheyFontEngine.AppendTextGCode(sb, $"{sp}", x0 + 6.0, 2.5, 2.6, 1800, (int)(0.3 * maxPwm), "M3");
            for (int p = 0; p < Math.Clamp(passes, 1, 10); p++)
                QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildRoundedRect(x0, 6.0, 12.0, 12.0, 0), sp, sVal, "M3");
        }
        sb.AppendLine("M9\nM5 S0");
        return sb.ToString();
    }

    public static string GenerateShakeTestGCode(double sizeMm = 40.0, int speedMmMin = 3000, int powerPct = 35, int maxPwm = 1000)
    {
        int sVal = (int)Math.Round((Math.Clamp(powerPct, 1, 100) / 100.0) * Math.Max(1, maxPwm));
        var sb = new StringBuilder();
        sb.AppendLine("; === LaserIA Shake / Backlash Test ===");
        sb.AppendLine("G90\nG21\nM5 S0");
        QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildRoundedRect(0, 0, sizeMm, sizeMm, 0), speedMmMin, sVal, "M3");
        QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildCircle(sizeMm * 0.5, sizeMm * 0.5, sizeMm * 0.45, 72), speedMmMin, sVal, "M3");
        sb.AppendLine($"F{speedMmMin}");
        sb.AppendLine("G0 X0 Y0 S0");
        sb.AppendLine($"M3 S{sVal}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{0:0.###}", sizeMm));
        sb.AppendLine("M5 S0");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X0 Y{0:0.###} S0", sizeMm));
        sb.AppendLine($"M3 S{sVal}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y0", sizeMm));
        sb.AppendLine("M5 S0");
        return sb.ToString();
    }
}
