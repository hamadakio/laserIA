using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public enum LivingHingePattern
{
    StraightInterleaved = 0,
    Wave = 1,
    DiamondLattice = 2
}

public sealed class LivingHingeRequest
{
    public LivingHingePattern Pattern { get; set; } = LivingHingePattern.StraightInterleaved;
    public double WidthMm { get; set; } = 80.0;
    public double HeightMm { get; set; } = 60.0;
    public double MaterialThicknessMm { get; set; } = 3.0;
    public string MaterialKind { get; set; } = "MDF"; // MDF | Plywood | Acrylic
    public double PitchMm { get; set; } = 3.0;       // spacing between slit columns
    public double CutLengthMm { get; set; } = 16.0;
    public double BridgeMm { get; set; } = 3.0;      // uncut gap between slits
    public double TargetBendRadiusMm { get; set; } = 25.0;
    public bool IncludeOuterBorder { get; set; } = true;
    public double OffsetXMm { get; set; } = 10.0;
    public double OffsetYMm { get; set; } = 10.0;
    public int CutSpeedMmMin { get; set; } = 260;
    public int CutPowerPct { get; set; } = 95;
    public int Passes { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record LivingHingeResult(
    string GCode,
    double MinBendRadiusMm,
    bool IsBendRadiusSafe,
    string? WarningMessage,
    int CutSegmentCount);

public static class LivingHingeGenerator
{
    public static LivingHingeResult Generate(LivingHingeRequest req)
    {
        double w = Math.Clamp(req.WidthMm, 10.0, 500.0);
        double h = Math.Clamp(req.HeightMm, 10.0, 500.0);
        double t = Math.Clamp(req.MaterialThicknessMm, 0.8, 12.0);
        double pitch = Math.Clamp(req.PitchMm, 1.5, 15.0);
        double cutLen = Math.Clamp(req.CutLengthMm, 4.0, h * 0.9);
        double bridge = Math.Clamp(req.BridgeMm, 1.0, 15.0);
        int speed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int sVal = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int passes = Math.Clamp(req.Passes, 1, 15);

        // Empirical minimum safe bend radius calculation based on torsional beam deflection per hinge cell
        double matFactor = req.MaterialKind.Trim().ToLowerInvariant() switch
        {
            "plywood" or "compensado" => 1.0,
            "acrylic" or "acrilico" or "acrílico" => 1.85,
            _ => 1.25 // MDF
        };
        double patternFactor = req.Pattern switch
        {
            LivingHingePattern.DiamondLattice => 0.85,
            LivingHingePattern.Wave => 0.92,
            _ => 1.0
        };

        int activeCols = Math.Max(1, (int)Math.Floor(w / pitch));
        double minRadius = Math.Round(matFactor * patternFactor * (t * 6.5) * (bridge / 3.0) * (16.0 / cutLen) * (pitch / 3.0) * Math.Max(0.7, 20.0 / Math.Max(8, activeCols)), 1);
        minRadius = Math.Clamp(minRadius, 6.0, 300.0);

        bool safe = req.TargetBendRadiusMm >= minRadius;
        string? warn = safe
            ? null
            : string.Format(
                CultureInfo.InvariantCulture,
                "Atenção: raio desejado ({0:0.#} mm) é menor que o raio mínimo seguro ({1:0.#} mm) para {2} {3:0.##}mm. Reduza o passo/ponte ou aumente a área da dobradiça.",
                req.TargetBendRadiusMm, minRadius, req.MaterialKind, t);

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Living Hinge ({0}, {1:0.#}x{2:0.#}mm, Rmin={3:0.#}mm) ===",
            req.Pattern, w, h, minRadius));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");
        sb.AppendLine($"F{speed}");

        int segCount = 0;
        double ox = req.OffsetXMm;
        double oy = req.OffsetYMm;

        for (int pass = 1; pass <= passes; pass++)
        {
            int colIdx = 0;
            for (double x = pitch; x < w - pitch * 0.4; x += pitch, colIdx++)
            {
                bool odd = (colIdx % 2 == 1);
                double stepY = cutLen + bridge;
                double yStart = odd ? -stepY * 0.5 : 0.0;

                for (double y = yStart; y < h; y += stepY)
                {
                    double y0 = Math.Max(0.0, y);
                    double y1 = Math.Min(h, y + cutLen);
                    if (y1 - y0 < 1.0) continue;

                    if (req.Pattern == LivingHingePattern.StraightInterleaved)
                    {
                        EmitSlit(sb, ox + x, oy + y0, ox + x, oy + y1, sVal);
                        segCount++;
                    }
                    else if (req.Pattern == LivingHingePattern.Wave)
                    {
                        double amp = Math.Min(pitch * 0.35, 1.5);
                        int steps = Math.Max(4, (int)Math.Ceiling((y1 - y0) / 2.0));
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", ox + x, oy + y0));
                        sb.AppendLine($"M3 S{sVal}");
                        for (int k = 1; k <= steps; k++)
                        {
                            double frac = k / (double)steps;
                            double py = y0 + (y1 - y0) * frac;
                            double px = x + Math.Sin(frac * Math.PI * 2.0) * amp * (odd ? -1.0 : 1.0);
                            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", ox + px, oy + py));
                        }
                        sb.AppendLine("M5 S0");
                        segCount++;
                    }
                    else // DiamondLattice
                    {
                        double halfD = Math.Min(pitch * 0.45, (y1 - y0) * 0.25);
                        double ym = (y0 + y1) * 0.5;
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", ox + x, oy + y0));
                        sb.AppendLine($"M3 S{sVal}");
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", ox + x + halfD, oy + ym));
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", ox + x, oy + y1));
                        sb.AppendLine("M5 S0");
                        segCount++;
                    }
                }
            }

            if (req.IncludeOuterBorder)
            {
                QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildRoundedRect(ox, oy, w, h, 0), speed, sVal, "M3");
            }
        }

        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M9");

        return new LivingHingeResult(sb.ToString(), minRadius, safe, warn, segCount);
    }

    private static void EmitSlit(StringBuilder sb, double x1, double y1, double x2, double y2, int sVal)
    {
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", x1, y1));
        sb.AppendLine($"M3 S{sVal}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", x2, y2));
        sb.AppendLine("M5 S0");
    }
}
