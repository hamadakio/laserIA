using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public enum QuickShapeKind
{
    Rectangle = 0,
    Circle = 1,
    Polygon = 2,
    Star = 3,
    Text = 4
}

public sealed class QuickShapeRequest
{
    public QuickShapeKind Shape { get; set; } = QuickShapeKind.Rectangle;
    public double WidthMm { get; set; } = 50;
    public double HeightMm { get; set; } = 30;
    public double CornerRadiusMm { get; set; } = 0;
    public double DiameterMm { get; set; } = 40;
    public double InnerHoleDiameterMm { get; set; } = 0;
    public int Sides { get; set; } = 6;
    public double RadiusMm { get; set; } = 25;
    public double InnerRadiusMm { get; set; } = 12;
    public string Text { get; set; } = "LASERIA";
    public double TextHeightMm { get; set; } = 10;
    public string FontFamily { get; set; } = TrueTypeFontEngine.HersheyLabel;
    public bool FontFill { get; set; } = false;

    public int GridCols { get; set; } = 1;
    public int GridRows { get; set; } = 1;
    public double SpacingXMm { get; set; } = 5;
    public double SpacingYMm { get; set; } = 5;

    public int SpeedMmMin { get; set; } = 600;
    public int PowerPct { get; set; } = 85;
    public int Passes { get; set; } = 1;
    public double ZStepMm { get; set; } = 0;
    public bool AirAssist { get; set; } = true;
    public string LaserMode { get; set; } = "M3";
    public int MaxPwm { get; set; } = 1000;
}

public static class QuickShapesGenerator
{
    public static string GenerateGCode(QuickShapeRequest req)
    {
        int speed = Math.Clamp(req.SpeedMmMin, 10, 20000);
        int sVal = (int)Math.Round((Math.Clamp(req.PowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int passes = Math.Clamp(req.Passes, 1, 30);
        int cols = Math.Clamp(req.GridCols, 1, 25);
        int rows = Math.Clamp(req.GridRows, 1, 25);
        string laserMode = string.Equals(req.LaserMode?.Trim(), "M4", StringComparison.OrdinalIgnoreCase) ? "M4" : "M3";

        var (unitW, unitH) = GetUnitBounds(req);
        double stepX = unitW + Math.Max(0, req.SpacingXMm);
        double stepY = unitH + Math.Max(0, req.SpacingYMm);

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA QuickShape: {req.Shape} ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");
        sb.AppendLine($"F{speed}");

        double curZ = 0;
        for (int p = 1; p <= passes; p++)
        {
            if (p > 1 && Math.Abs(req.ZStepMm) > 1e-4)
            {
                curZ -= Math.Abs(req.ZStepMm);
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 Z{0:0.###}", curZ));
            }

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    double ox = c * stepX;
                    double oy = r * stepY;

                    switch (req.Shape)
                    {
                        case QuickShapeKind.Rectangle:
                            EmitLoop(sb, BuildRoundedRect(ox, oy, req.WidthMm, req.HeightMm, req.CornerRadiusMm), speed, sVal, laserMode);
                            break;
                        case QuickShapeKind.Circle:
                            if (req.InnerHoleDiameterMm > 0.5 && req.InnerHoleDiameterMm < req.DiameterMm)
                                EmitLoop(sb, BuildCircle(ox + req.DiameterMm * 0.5, oy + req.DiameterMm * 0.5, req.InnerHoleDiameterMm * 0.5), speed, sVal, laserMode);
                            EmitLoop(sb, BuildCircle(ox + req.DiameterMm * 0.5, oy + req.DiameterMm * 0.5, req.DiameterMm * 0.5), speed, sVal, laserMode);
                            break;
                        case QuickShapeKind.Polygon:
                            EmitLoop(sb, BuildPolygon(ox + req.RadiusMm, oy + req.RadiusMm, req.RadiusMm, Math.Clamp(req.Sides, 3, 24)), speed, sVal, laserMode);
                            break;
                        case QuickShapeKind.Star:
                            EmitLoop(sb, BuildStar(ox + req.RadiusMm, oy + req.RadiusMm, req.RadiusMm, req.InnerRadiusMm, Math.Clamp(req.Sides, 3, 24)), speed, sVal, laserMode);
                            break;
                        case QuickShapeKind.Text:
                            TrueTypeFontEngine.AppendTextGCode(sb, req.Text, ox + unitW * 0.5, oy + unitH * 0.5, req.TextHeightMm, speed, sVal, laserMode, req.FontFamily, req.FontFill);
                            break;
                    }
                }
            }
        }

        if (req.AirAssist) sb.AppendLine("M9");
        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    private static (double W, double H) GetUnitBounds(QuickShapeRequest r) => r.Shape switch
    {
        QuickShapeKind.Rectangle => (Math.Max(1, r.WidthMm), Math.Max(1, r.HeightMm)),
        QuickShapeKind.Circle => (Math.Max(1, r.DiameterMm), Math.Max(1, r.DiameterMm)),
        QuickShapeKind.Polygon or QuickShapeKind.Star => (Math.Max(2, r.RadiusMm * 2), Math.Max(2, r.RadiusMm * 2)),
        QuickShapeKind.Text => TrueTypeFontEngine.MeasureText(r.Text, r.TextHeightMm, r.FontFamily),
        _ => (40, 40)
    };

    public static void EmitLoop(StringBuilder sb, IReadOnlyList<(double X, double Y)> pts, int speed, int sVal, string laserMode)
    {
        if (pts.Count < 2) return;
        sb.AppendLine($"F{speed}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", pts[0].X, pts[0].Y));
        sb.AppendLine($"{laserMode} S{sVal}");
        for (int i = 1; i < pts.Count; i++)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", pts[i].X, pts[i].Y));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", pts[0].X, pts[0].Y));
        sb.AppendLine("M5 S0");
    }

    public static List<(double X, double Y)> BuildCircle(double cx, double cy, double r, int steps = 64)
    {
        var pts = new List<(double, double)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double a = (2 * Math.PI * i) / steps;
            pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        return pts;
    }

    public static List<(double X, double Y)> BuildRoundedRect(double x, double y, double w, double h, double r)
    {
        r = Math.Clamp(r, 0, Math.Min(w, h) * 0.48);
        if (r <= 0.05)
            return new List<(double, double)> { (x, y), (x + w, y), (x + w, y + h), (x, y + h) };

        var pts = new List<(double, double)>();
        void Arc(double acx, double acy, double a0, double a1)
        {
            for (int i = 0; i <= 8; i++)
            {
                double a = (a0 + (a1 - a0) * (i / 8.0)) * Math.PI / 180.0;
                pts.Add((acx + r * Math.Cos(a), acy + r * Math.Sin(a)));
            }
        }
        Arc(x + w - r, y + r, -90, 0);
        Arc(x + w - r, y + h - r, 0, 90);
        Arc(x + r, y + h - r, 90, 180);
        Arc(x + r, y + r, 180, 270);
        return pts;
    }

    public static List<(double X, double Y)> BuildPolygon(double cx, double cy, double r, int sides)
    {
        var pts = new List<(double, double)>(sides);
        for (int i = 0; i < sides; i++)
        {
            double a = (2 * Math.PI * i) / sides - Math.PI * 0.5;
            pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        return pts;
    }

    public static List<(double X, double Y)> BuildStar(double cx, double cy, double outerR, double innerR, int points)
    {
        int total = points * 2;
        var pts = new List<(double, double)>(total);
        for (int i = 0; i < total; i++)
        {
            double r = (i & 1) == 0 ? outerR : innerR;
            double a = (Math.PI * i) / points + Math.PI * 0.5;
            pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        return pts;
    }
}
