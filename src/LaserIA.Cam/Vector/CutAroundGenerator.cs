using System.Globalization;
using Clipper2Lib;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public static class CutAroundGenerator
{
    private const double Scale = 1000.0;

    public static void ApplyToDocument(GCodeDocument doc, CutAroundConfig config, int maxPwm = 1000)
    {
        if (!doc.DrawingBounds.IsValid)
            throw new InvalidOperationException("Não há geometria de gravação válida para aplicar o corte em volta.");

        config.ValidateAndClamp();
        var bounds = doc.DrawingBounds;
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
        double cx = (minX + maxX) * 0.5;
        double cy = (minY + maxY) * 0.5;
        double w = maxX - minX;
        double h = maxY - minY;

        switch (cfg.Shape)
        {
            case CutAroundShape.RoundedRectangle:
                return BuildRoundedRect(minX, minY, w, h, Math.Min(cfg.CornerRadiusMm, Math.Min(w, h) * 0.48));
            case CutAroundShape.Circle:
            {
                double radius = Math.Sqrt(w * w + h * h) * 0.5;
                return BuildEllipse(cx, cy, radius, radius);
            }
            case CutAroundShape.Ellipse:
                return BuildEllipse(cx, cy, w * 0.5 * 1.15, h * 0.5 * 1.15);
            case CutAroundShape.Contour:
                return BuildClipperContour(doc, minX, minY, maxX, maxY, m);
            default:
                return new List<(double, double)> { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) };
        }
    }

    private static List<(double X, double Y)> BuildClipperContour(GCodeDocument doc, double fallbackMinX, double fallbackMinY, double fallbackMaxX, double fallbackMaxY, double marginMm)
    {
        var pts = doc.GetBurningPointsSample(8000);
        if (pts.Count < 3)
            return new List<(double, double)> { (fallbackMinX, fallbackMinY), (fallbackMaxX, fallbackMinY), (fallbackMaxX, fallbackMaxY), (fallbackMinX, fallbackMaxY) };

        var hull = FramingGenerator.ComputeConvexHull(pts);
        if (hull.Count < 3)
            return new List<(double, double)> { (fallbackMinX, fallbackMinY), (fallbackMaxX, fallbackMinY), (fallbackMaxX, fallbackMaxY), (fallbackMinX, fallbackMaxY) };

        var path = new Path64(hull.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale))));
        var paths = new Paths64 { path };
        double offsetScaled = Math.Max(0.2, marginMm) * Scale;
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
            const int segs = 8;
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

    private static List<(double X, double Y)> BuildEllipse(double cx, double cy, double rx, double ry)
    {
        const int steps = 72;
        var pts = new List<(double, double)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double a = (2.0 * Math.PI * i) / steps;
            pts.Add((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
        }
        return pts;
    }
}
