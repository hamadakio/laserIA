using System.Globalization;
using Clipper2Lib;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public static class CutAroundGenerator
{
    private const double Scale = 1000.0;

    public static void ApplyToDocument(GCodeDocument doc, CutAroundConfig config, int maxPwm = 1000)
    {
        var bounds = doc.EngravingBounds.IsValid ? doc.EngravingBounds : doc.DrawingBounds;
        if (!bounds.IsValid)
            throw new InvalidOperationException("Não há geometria de gravação válida para aplicar o corte em volta.");

        config.ValidateAndClamp();
        var poly = BuildPolygon(doc, bounds, config);

        var commands = new List<GCodeCommand>();
        void Add(string line)
        {
            var c = GCodeParser.ParseLine(line, "CUT", "#F97316", GCodeStepKind.CutAround);
            if (c != null) commands.Add(c);
        }

        int sVal = (int)Math.Round((config.PowerPercent / 100.0) * Math.Max(1, maxPwm));
        Add("; === CutAround (Corte em Volta) ===");
        Add("G90");
        Add("G21");
        Add("M5 S0");
        if (config.AirAssist) Add("M8");
        Add($"F{config.SpeedMmMin}");

        double curZ = 0.0;
        for (int pass = 1; pass <= config.Passes; pass++)
        {
            if (pass > 1 && config.ZStepMm > 0)
            {
                curZ -= config.ZStepMm;
                Add($"G0 Z{curZ.ToString("0.###", CultureInfo.InvariantCulture)}");
            }

            var p0 = poly[0];
            Add($"G0 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)} S0");
            Add($"{config.LaserMode} S{sVal}");
            for (int i = 1; i < poly.Count; i++)
                Add($"G1 X{poly[i].X.ToString("0.###", CultureInfo.InvariantCulture)} Y{poly[i].Y.ToString("0.###", CultureInfo.InvariantCulture)}");
            Add($"G1 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)}");
            Add("M5 S0");
        }

        if (config.AirAssist) Add("M9");
        doc.SetCutAround(config, commands, poly, maxPwm);
    }

    public static List<(double X, double Y)> BuildPolygon(GCodeDocument doc, BoundingBox bounds, CutAroundConfig cfg)
    {
        double m = cfg.MarginMm;
        double minX = bounds.MinX - m;
        double maxX = bounds.MaxX + m;
        double minY = bounds.MinY - m;
        double maxY = bounds.MaxY + m;
        double cx = bounds.CenterX;
        double cy = bounds.CenterY;
        double w = maxX - minX;
        double h = maxY - minY;

        switch (cfg.Shape)
        {
            case CutAroundShape.RoundedRectangle:
                return BuildRoundedRect(minX, minY, w, h, Math.Min(cfg.CornerRadiusMm, Math.Min(w, h) * 0.48));

            case CutAroundShape.Circle:
            {
                var pts = doc.GetEngravingBurningPointsSample(12000);
                if (pts.Count >= 2)
                {
                    var (mecCx, mecCy, mecR) = ComputeMinimumEnclosingCircle(pts);
                    double r = Math.Max(0.1, mecR + m);
                    return BuildEllipse(mecCx, mecCy, r, r, 72);
                }
                double fallbackR = Math.Max(bounds.Width, bounds.Height) * 0.5 + m;
                return BuildEllipse(cx, cy, fallbackR, fallbackR, 72);
            }

            case CutAroundShape.Ellipse:
            {
                double rx0 = Math.Max(0.1, bounds.Width * 0.5);
                double ry0 = Math.Max(0.1, bounds.Height * 0.5);
                var pts = doc.GetEngravingBurningPointsSample(12000);
                double maxNorm = 1.0;
                foreach (var p in pts)
                {
                    double nx = (p.X - cx) / rx0;
                    double ny = (p.Y - cy) / ry0;
                    double norm = Math.Sqrt(nx * nx + ny * ny);
                    if (norm > maxNorm) maxNorm = norm;
                }
                return BuildEllipse(cx, cy, rx0 * maxNorm + m, ry0 * maxNorm + m, 72);
            }

            case CutAroundShape.Contour:
                return BuildClipperContour(doc, minX, minY, maxX, maxY, m);

            default:
                return new List<(double, double)> { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) };
        }
    }

    public static (double Cx, double Cy, double Radius) ComputeMinimumEnclosingCircle(IReadOnlyList<(double X, double Y)> rawPoints)
    {
        var hull = rawPoints.Count > 3 ? FramingGenerator.ComputeConvexHull(rawPoints) : rawPoints.ToList();
        if (hull.Count == 0) return (0, 0, 0);
        if (hull.Count == 1) return (hull[0].X, hull[0].Y, 0);

        // Deterministic Welzl iterative O(n) on hull vertices
        var pts = hull.ToList();
        var circle = MakeCircle2(pts[0], pts[1]);

        for (int i = 2; i < pts.Count; i++)
        {
            if (IsInside(circle, pts[i])) continue;
            circle = (pts[i].X, pts[i].Y, 0.0);
            for (int j = 0; j < i; j++)
            {
                if (IsInside(circle, pts[j])) continue;
                circle = MakeCircle2(pts[i], pts[j]);
                for (int k = 0; k < j; k++)
                {
                    if (IsInside(circle, pts[k])) continue;
                    circle = MakeCircle3(pts[i], pts[j], pts[k]);
                }
            }
        }
        return circle;
    }

    private static bool IsInside((double Cx, double Cy, double R) c, (double X, double Y) p)
    {
        double dx = p.X - c.Cx, dy = p.Y - c.Cy;
        return dx * dx + dy * dy <= (c.R + 1e-6) * (c.R + 1e-6);
    }

    private static (double Cx, double Cy, double R) MakeCircle2((double X, double Y) a, (double X, double Y) b)
    {
        double cx = (a.X + b.X) * 0.5;
        double cy = (a.Y + b.Y) * 0.5;
        double r = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) * 0.5;
        return (cx, cy, r);
    }

    private static (double Cx, double Cy, double R) MakeCircle3((double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
    {
        double ox = (Math.Min(Math.Min(a.X, b.X), c.X) + Math.Max(Math.Max(a.X, b.X), c.X)) * 0.5;
        double oy = (Math.Min(Math.Min(a.Y, b.Y), c.Y) + Math.Max(Math.Max(a.Y, b.Y), c.Y)) * 0.5;
        double ax = a.X - ox, ay = a.Y - oy;
        double bx = b.X - ox, by = b.Y - oy;
        double cx = c.X - ox, cy = c.Y - oy;
        double d = (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by)) * 2.0;
        if (Math.Abs(d) < 1e-12)
        {
            var c12 = MakeCircle2(a, b);
            var c23 = MakeCircle2(b, c);
            var c13 = MakeCircle2(a, c);
            return c12.R >= c23.R && c12.R >= c13.R ? c12 : (c23.R >= c13.R ? c23 : c13);
        }
        double a2 = ax * ax + ay * ay, b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
        double ux = ox + (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
        double uy = oy + (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;
        double r = Math.Sqrt((a.X - ux) * (a.X - ux) + (a.Y - uy) * (a.Y - uy));
        return (ux, uy, r);
    }

    private static List<(double X, double Y)> BuildClipperContour(GCodeDocument doc, double fallbackMinX, double fallbackMinY, double fallbackMaxX, double fallbackMaxY, double marginMm)
    {
        var pts = doc.GetEngravingBurningPointsSample(12000);
        if (pts.Count < 3)
            return new List<(double, double)> { (fallbackMinX, fallbackMinY), (fallbackMaxX, fallbackMinY), (fallbackMaxX, fallbackMaxY), (fallbackMinX, fallbackMaxY) };

        var hull = FramingGenerator.ComputeConvexHull(pts);
        if (hull.Count < 3)
            return new List<(double, double)> { (fallbackMinX, fallbackMinY), (fallbackMaxX, fallbackMinY), (fallbackMaxX, fallbackMaxY), (fallbackMinX, fallbackMaxY) };

        if (marginMm <= 1e-4)
            return hull;

        var path = new Path64(hull.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale))));
        var paths = new Paths64 { path };
        double offsetScaled = marginMm * Scale;
        var inflated = Clipper.InflatePaths(paths, offsetScaled, JoinType.Round, EndType.Polygon);

        if (inflated.Count == 0 || inflated[0].Count < 3)
            return hull;

        return inflated[0].Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList();
    }

    private static List<(double X, double Y)> BuildRoundedRect(double x, double y, double w, double h, double r)
    {
        if (r <= 0.05)
            return new List<(double, double)> { (x, y), (x + w, y), (x + w, y + h), (x, y + h) };

        var pts = new List<(double, double)>();
        void Arc(double acx, double acy, double a0, double a1)
        {
            const int segs = 12;
            for (int i = 0; i <= segs; i++)
            {
                double a = (a0 + (a1 - a0) * (i / (double)segs)) * Math.PI / 180.0;
                pts.Add((acx + r * Math.Cos(a), acy + r * Math.Sin(a)));
            }
        }
        Arc(x + w - r, y + r, -90, 0);
        Arc(x + w - r, y + h - r, 0, 90);
        Arc(x + r, y + h - r, 90, 180);
        Arc(x + r, y + r, 180, 270);
        return pts;
    }

    private static List<(double X, double Y)> BuildEllipse(double cx, double cy, double rx, double ry, int steps = 72)
    {
        var pts = new List<(double, double)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double a = (2.0 * Math.PI * i) / steps;
            pts.Add((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
        }
        return pts;
    }
}
