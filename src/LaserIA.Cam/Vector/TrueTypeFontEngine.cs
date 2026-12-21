using System.Globalization;
using System.Text;
using SkiaSharp;

namespace LaserIA.Cam.Vector;

public static class TrueTypeFontEngine
{
    public const string HersheyLabel = "Hershey (Traço Único)";

    public static bool IsTrueTypeFont(string? fontFamily)
    {
        if (string.IsNullOrWhiteSpace(fontFamily)) return false;
        var f = fontFamily.Trim();
        return !f.StartsWith("Hershey", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> ListInstalledFonts()
    {
        var list = new List<string> { HersheyLabel };
        try
        {
            var families = SKFontManager.Default.FontFamilies
                .Where(f => !string.IsNullOrWhiteSpace(f) && !f.StartsWith('@'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
            list.AddRange(families);
        }
        catch { }
        return list;
    }

    public static (double Width, double Height) MeasureText(string text, double heightMm, string? fontFamily)
    {
        if (!IsTrueTypeFont(fontFamily) || string.IsNullOrWhiteSpace(text))
            return HersheyFontEngine.MeasureText(text, heightMm);

        using var typeface = SKTypeface.FromFamilyName(fontFamily!.Trim()) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 100f);
        using var path = font.GetTextPath(text, new SKPoint(0, 0));
        if (path == null || path.IsEmpty)
            return HersheyFontEngine.MeasureText(text, heightMm);

        var bounds = path.TightBounds;
        if (bounds.Height <= 0.1f || bounds.Width <= 0.1f)
            return HersheyFontEngine.MeasureText(text, heightMm);

        double scale = Math.Max(1.0, heightMm) / bounds.Height;
        return (Math.Round(bounds.Width * scale, 2), Math.Round(heightMm, 2));
    }

    public static void AppendTextGCode(
        StringBuilder sb,
        string text,
        double centerX,
        double centerY,
        double heightMm,
        int speedMmMin,
        int sVal,
        string laserMode,
        string? fontFamily = null,
        bool fill = false,
        double fillIntervalMm = 0.2)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        if (!IsTrueTypeFont(fontFamily))
        {
            HersheyFontEngine.AppendTextGCode(sb, text, centerX, centerY, heightMm, speedMmMin, sVal, laserMode);
            return;
        }

        var contours = BuildScaledContours(text, centerX, centerY, heightMm, fontFamily!);
        if (contours.Count == 0)
        {
            HersheyFontEngine.AppendTextGCode(sb, text, centerX, centerY, heightMm, speedMmMin, sVal, laserMode);
            return;
        }

        sb.AppendLine($"F{speedMmMin}");

        if (fill)
            AppendEvenOddScanlineFill(sb, contours, fillIntervalMm, sVal, laserMode);

        var ordered = VectorPathOptimizer.OptimizePolylines(contours, allowReversal: false, startX: centerX, startY: centerY);
        foreach (var poly in ordered)
        {
            if (poly.Count < 2) continue;
            var p0 = poly[0];
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", p0.X, p0.Y));
            sb.AppendLine($"{laserMode} S{sVal}");
            for (int i = 1; i < poly.Count; i++)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", poly[i].X, poly[i].Y));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", p0.X, p0.Y));
            sb.AppendLine("M5 S0");
        }
    }

    private static List<List<(double X, double Y)>> BuildScaledContours(
        string text,
        double centerX,
        double centerY,
        double heightMm,
        string fontFamily)
    {
        using var typeface = SKTypeface.FromFamilyName(fontFamily.Trim()) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 120f);
        using var path = font.GetTextPath(text, new SKPoint(0, 0));
        if (path == null || path.IsEmpty)
            return new List<List<(double X, double Y)>>();

        var rawContours = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? current = null;
        SKPoint lastPt = new(0, 0);

        using (var iter = path.CreateRawIterator())
        {
            var pts = new SKPoint[4];
            SKPathVerb verb;
            while ((verb = iter.Next(pts)) != SKPathVerb.Done)
            {
                switch (verb)
                {
                    case SKPathVerb.Move:
                        if (current is { Count: >= 2 }) rawContours.Add(current);
                        current = new List<(double X, double Y)> { (pts[0].X, pts[0].Y) };
                        lastPt = pts[0];
                        break;

                    case SKPathVerb.Line:
                        current ??= new List<(double X, double Y)> { (pts[0].X, pts[0].Y) };
                        current.Add((pts[1].X, pts[1].Y));
                        lastPt = pts[1];
                        break;

                    case SKPathVerb.Quad:
                        current ??= new List<(double X, double Y)> { (pts[0].X, pts[0].Y) };
                        SampleQuad(current, pts[0], pts[1], pts[2], 8);
                        lastPt = pts[2];
                        break;

                    case SKPathVerb.Conic:
                        current ??= new List<(double X, double Y)> { (pts[0].X, pts[0].Y) };
                        SampleConic(current, pts[0], pts[1], pts[2], iter.ConicWeight(), 8);
                        lastPt = pts[2];
                        break;

                    case SKPathVerb.Cubic:
                        current ??= new List<(double X, double Y)> { (pts[0].X, pts[0].Y) };
                        SampleCubic(current, pts[0], pts[1], pts[2], pts[3], 10);
                        lastPt = pts[3];
                        break;

                    case SKPathVerb.Close:
                        if (current is { Count: >= 3 }) rawContours.Add(current);
                        current = null;
                        break;
                }
            }
        }
        if (current is { Count: >= 2 }) rawContours.Add(current);
        if (rawContours.Count == 0) return rawContours;

        double minX = rawContours.SelectMany(c => c).Min(p => p.X);
        double maxX = rawContours.SelectMany(c => c).Max(p => p.X);
        double minY = rawContours.SelectMany(c => c).Min(p => p.Y);
        double maxY = rawContours.SelectMany(c => c).Max(p => p.Y);

        double rawH = Math.Max(1.0, maxY - minY);
        double scale = Math.Max(1.0, heightMm) / rawH;
        double rcx = (minX + maxX) * 0.5;
        double rcy = (minY + maxY) * 0.5;

        // Flip Y from Skia Y-down to CNC Y-up and center on (centerX, centerY)
        return rawContours.Select(poly =>
            poly.Select(p => (
                centerX + (p.X - rcx) * scale,
                centerY - (p.Y - rcy) * scale)).ToList()).ToList();
    }

    private static void AppendEvenOddScanlineFill(
        StringBuilder sb,
        List<List<(double X, double Y)>> contours,
        double fillIntervalMm,
        int sVal,
        string laserMode)
    {
        var closed = contours.Where(c => c.Count >= 3).ToList();
        if (closed.Count == 0) return;

        double minY = closed.SelectMany(c => c).Min(p => p.Y);
        double maxY = closed.SelectMany(c => c).Max(p => p.Y);
        double step = Math.Clamp(fillIntervalMm, 0.08, 1.5);
        bool ltr = true;

        for (double y = minY + step * 0.5; y < maxY; y += step)
        {
            var xs = new List<double>();
            foreach (var poly in closed)
            {
                int n = poly.Count;
                for (int i = 0; i < n; i++)
                {
                    var a = poly[i];
                    var b = poly[(i + 1) % n];
                    if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                    {
                        double x = a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                        xs.Add(x);
                    }
                }
            }

            if (xs.Count < 2) continue;
            xs.Sort();

            var segs = new List<(double X1, double X2)>();
            for (int i = 0; i + 1 < xs.Count; i += 2)
            {
                if (xs[i + 1] - xs[i] > 0.05)
                    segs.Add((xs[i], xs[i + 1]));
            }
            if (!ltr) segs.Reverse();

            foreach (var (x1, x2) in segs)
            {
                double sx = ltr ? x1 : x2;
                double ex = ltr ? x2 : x1;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", sx, y));
                sb.AppendLine($"{laserMode} S{sVal}");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", ex));
                sb.AppendLine("M5 S0");
            }
            ltr = !ltr;
        }
    }

    private static void SampleQuad(List<(double X, double Y)> target, SKPoint p0, SKPoint p1, SKPoint p2, int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            target.Add((
                mt * mt * p0.X + 2 * mt * t * p1.X + t * t * p2.X,
                mt * mt * p0.Y + 2 * mt * t * p1.Y + t * t * p2.Y));
        }
    }

    private static void SampleConic(List<(double X, double Y)> target, SKPoint p0, SKPoint p1, SKPoint p2, float w, int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            double denom = mt * mt + 2 * w * mt * t + t * t;
            if (Math.Abs(denom) < 1e-6) denom = 1e-6;
            target.Add((
                (mt * mt * p0.X + 2 * w * mt * t * p1.X + t * t * p2.X) / denom,
                (mt * mt * p0.Y + 2 * w * mt * t * p1.Y + t * t * p2.Y) / denom));
        }
    }

    private static void SampleCubic(List<(double X, double Y)> target, SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            target.Add((
                mt * mt * mt * p0.X + 3 * mt * mt * t * p1.X + 3 * mt * t * t * p2.X + t * t * t * p3.X,
                mt * mt * mt * p0.Y + 3 * mt * mt * t * p1.Y + 3 * mt * t * t * p2.Y + t * t * t * p3.Y));
        }
    }
}
