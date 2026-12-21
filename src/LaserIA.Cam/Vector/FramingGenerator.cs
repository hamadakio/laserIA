using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public enum FramingMode
{
    BoundingBox = 0,
    RubberBand = 1,
    RotaryCenterline = 2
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
        int loops = 1,
        double? startFromX = null,
        double? startFromY = null)
    {
        var bounds = doc.TotalBounds.IsValid && !doc.DrawingBounds.IsValid ? doc.TotalBounds : doc.DrawingBounds;
        if (!bounds.IsValid)
            throw new InvalidOperationException("Não há trabalho válido carregado para enquadramento.");

        int safeS = ClampSafeGuidePowerS(guidePowerS, maxPwm);
        int speed = Math.Clamp(speedMmMin, 100, 15000);
        int loopCount = Math.Clamp(loops, 1, 10);

        if (mode == FramingMode.RotaryCenterline)
        {
            var sbRot = new StringBuilder();
            sbRot.AppendLine($"; === LaserIA Framing (RotaryCenterline, {loopCount}x) ===");
            sbRot.AppendLine("G90");
            sbRot.AppendLine("G21");
            sbRot.AppendLine("M5 S0");
            sbRot.AppendLine($"F{speed}");
            double cy = bounds.CenterY;
            double tickHalf = Math.Min(4.0, Math.Max(1.0, bounds.Height * 0.05));
            sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", bounds.MinX, cy));
            if (safeS > 0) sbRot.AppendLine($"M3 S{safeS}");
            for (int l = 0; l < loopCount; l++)
            {
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MaxX, cy));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MaxX, cy + tickHalf));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MaxX, cy - tickHalf));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MaxX, cy));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MinX, cy));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MinX, cy + tickHalf));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MinX, cy - tickHalf));
                sbRot.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", bounds.MinX, cy));
            }
            sbRot.AppendLine("M5 S0");
            return sbRot.ToString();
        }

        List<(double X, double Y)> poly;
        if (mode == FramingMode.RubberBand)
        {
            var outerPolys = doc.HasCutAround
                ? doc.CutAroundPolygons.Skip(doc.CutAroundInnerCount).Where(p => p.Count >= 3).ToList()
                : new List<IReadOnlyList<(double X, double Y)>>();
            if (outerPolys.Count == 1)
            {
                poly = ResampleClosedPolygon(outerPolys[0], 48);
            }
            else if (outerPolys.Count > 1)
            {
                var allCutPts = outerPolys.SelectMany(p => p).ToList();
                poly = allCutPts.Count >= 3 ? ResampleClosedPolygon(ComputeConvexHull(allCutPts), 48) : BuildBoundingBoxPoly(bounds);
            }
            else
            {
                var pts = doc.GetBurningPointsSample(12000);
                poly = pts.Count >= 3 ? ResampleClosedPolygon(ComputeConvexHull(pts), 48) : BuildBoundingBoxPoly(bounds);
            }
        }
        else
        {
            poly = BuildBoundingBoxPoly(bounds);
        }

        if (startFromX.HasValue && startFromY.HasValue && poly.Count > 1)
        {
            poly = RotatePolygonToNearestVertex(poly, startFromX.Value, startFromY.Value);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"; === LaserIA Framing ({mode}, {loopCount}x) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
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

    private static List<(double X, double Y)> ResampleClosedPolygon(IReadOnlyList<(double X, double Y)> poly, int maxPoints)
    {
        if (poly.Count <= maxPoints)
            return poly.ToList();

        var result = new List<(double X, double Y)>(maxPoints);
        double step = (double)poly.Count / maxPoints;
        for (int i = 0; i < maxPoints; i++)
        {
            int idx = Math.Min(poly.Count - 1, (int)Math.Floor(i * step));
            result.Add(poly[idx]);
        }
        return result;
    }

    private static List<(double X, double Y)> RotatePolygonToNearestVertex(IReadOnlyList<(double X, double Y)> poly, double x, double y)
    {
        int bestIdx = 0;
        double bestDistSq = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
        {
            double dx = poly[i].X - x;
            double dy = poly[i].Y - y;
            double dSq = dx * dx + dy * dy;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestIdx = i;
            }
        }

        if (bestIdx == 0)
            return poly.ToList();

        var rotated = new List<(double X, double Y)>(poly.Count);
        for (int i = bestIdx; i < poly.Count; i++)
            rotated.Add(poly[i]);
        for (int i = 0; i < bestIdx; i++)
            rotated.Add(poly[i]);
        return rotated;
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
