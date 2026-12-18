using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public enum FramingMode
{
    BoundingBox = 0,
    RubberBand = 1
}

public static class FramingGenerator
{
    public static int ClampSafeGuidePowerS(int requestedS, int maxPwm)
    {
        int safeCeiling = Math.Max(1, Math.Min(50, (int)Math.Round(Math.Max(1, maxPwm) * 0.05)));
        return Math.Clamp(requestedS, 0, safeCeiling);
    }

    public static string GenerateFramingGCode(
        GCodeDocument doc,
        FramingMode mode,
        int speedMmMin,
        int guidePowerS,
        int maxPwm,
        int loops = 1)
    {
        var bounds = doc.TotalBounds.IsValid && !doc.DrawingBounds.IsValid ? doc.TotalBounds : doc.DrawingBounds;
        if (!bounds.IsValid)
            throw new InvalidOperationException("Não há trabalho válido carregado para enquadramento.");

        List<(double X, double Y)> poly;
        if (mode == FramingMode.RubberBand)
        {
            if (doc.HasCutAround && doc.CutAroundPolygon.Count >= 3)
            {
                poly = doc.CutAroundPolygon.ToList();
            }
            else
            {
                var pts = doc.GetBurningPointsSample(12000);
                poly = pts.Count >= 3 ? ComputeConvexHull(pts) : BuildBoundingBoxPoly(bounds);
            }
        }
        else
        {
            poly = BuildBoundingBoxPoly(bounds);
        }

        int safeS = ClampSafeGuidePowerS(guidePowerS, maxPwm);
        int speed = Math.Clamp(speedMmMin, 100, 15000);
        int loopCount = Math.Clamp(loops, 1, 10);

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA Framing ({mode}, {loopCount}x) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine($"F{speed}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", poly[0].X, poly[0].Y));

        if (safeS > 0)
            sb.AppendLine($"M3 S{safeS}");

        for (int l = 0; l < loopCount; l++)
        {
            for (int i = 1; i < poly.Count; i++)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", poly[i].X, poly[i].Y));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", poly[0].X, poly[0].Y));
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    public static List<(double X, double Y)> BuildBoundingBoxPoly(BoundingBox b) => new()
    {
        (b.MinX, b.MinY),
        (b.MaxX, b.MinY),
        (b.MaxX, b.MaxY),
        (b.MinX, b.MaxY)
    };

    public static List<(double X, double Y)> ComputeConvexHull(IReadOnlyList<(double X, double Y)> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count <= 2) return sorted;

        static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        var lower = new List<(double X, double Y)>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        var upper = new List<(double X, double Y)>();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }
}
