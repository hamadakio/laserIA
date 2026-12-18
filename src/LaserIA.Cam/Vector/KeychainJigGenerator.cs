using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public enum JigShape
{
    Circle = 0,
    Square = 1,
    Rectangle = 2
}

public sealed class KeychainJigRequest
{
    public JigShape Shape { get; set; } = JigShape.Circle;
    public double DiameterMm { get; set; } = 40.0;
    public double WidthMm { get; set; } = 40.0;
    public double HeightMm { get; set; } = 30.0;
    public double CornerRadiusMm { get; set; } = 3.0;
    public int GridCols { get; set; } = 2;
    public int GridRows { get; set; } = 2;
    public double SpacingXMm { get; set; } = 5.0;
    public double SpacingYMm { get; set; } = 5.0;
    public double OriginXMm { get; set; } = 10.0;
    public double OriginYMm { get; set; } = 10.0;
    public double HoleDiameterMm { get; set; } = 3.5;
    public double HoleMarginMm { get; set; } = 3.0;
    public bool ShowCrosshair { get; set; } = true;
    public int SpeedMmMin { get; set; } = 3000;
    public int PowerPct { get; set; } = 30;
    public int MaxPwm { get; set; } = 1000;
}

public static class KeychainJigGenerator
{
    public static string GenerateGCode(KeychainJigRequest req)
    {
        double w = req.Shape == JigShape.Circle ? req.DiameterMm : req.WidthMm;
        double h = req.Shape switch
        {
            JigShape.Circle => req.DiameterMm,
            JigShape.Square => req.WidthMm,
            _ => req.HeightMm
        };
        w = Math.Max(5, w);
        h = Math.Max(5, h);

        int cols = Math.Clamp(req.GridCols, 1, 30);
        int rows = Math.Clamp(req.GridRows, 1, 30);
        int speed = Math.Clamp(req.SpeedMmMin, 100, 20000);
        int sVal = (int)Math.Round((Math.Clamp(req.PowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));

        var sb = new StringBuilder();
        sb.AppendLine("; === LaserIA Keychain Jig (Gabarito Multi-Peças) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double x = req.OriginXMm + c * (w + req.SpacingXMm);
                double y = req.OriginYMm + r * (h + req.SpacingYMm);
                double cx = x + w * 0.5;
                double cy = y + h * 0.5;

                var outline = req.Shape == JigShape.Circle
                    ? QuickShapesGenerator.BuildCircle(cx, cy, w * 0.5, 64)
                    : QuickShapesGenerator.BuildRoundedRect(x, y, w, h, req.CornerRadiusMm);
                QuickShapesGenerator.EmitLoop(sb, outline, speed, sVal, "M3");

                if (req.HoleDiameterMm > 0.5)
                {
                    double hr = req.HoleDiameterMm * 0.5;
                    double hy = y + h - req.HoleMarginMm - hr;
                    QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildCircle(cx, hy, hr, 32), speed, sVal, "M3");
                }

                if (req.ShowCrosshair)
                {
                    double arm = Math.Min(w, h) * 0.12;
                    sb.AppendLine($"F{speed}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", cx - arm, cy));
                    sb.AppendLine($"M3 S{sVal}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", cx + arm));
                    sb.AppendLine("M5 S0");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", cx, cy - arm));
                    sb.AppendLine($"M3 S{sVal}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###}", cy + arm));
                    sb.AppendLine("M5 S0");
                }
            }
        }

        return sb.ToString();
    }
}
