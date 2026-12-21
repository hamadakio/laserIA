using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public sealed record PassThroughSection(
    int Index,
    double SourceMinYMm,
    double SourceMaxYMm,
    string GCode,
    int SegmentCount,
    List<(double X, double Y)> RegistrationMarksTopMm,
    List<(double X, double Y)> ExpectedMarksNextSectionMm);

public sealed record PassThroughSplitResult(
    int SectionCount,
    double SectionHeightMm,
    List<PassThroughSection> Sections);

public static class PassThroughSplitter
{
    public static PassThroughSplitResult Split(
        GCodeDocument doc,
        double usableBedHeightMm,
        double topBottomMarginMm = 10.0,
        int registrationPowerPct = 35,
        int maxPwm = 1000)
    {
        var bounds = doc.DrawingBounds.IsValid ? doc.DrawingBounds : doc.TotalBounds;
        if (!bounds.IsValid)
            throw new InvalidOperationException("Não há trabalho carregado para fatiar em Pass-Through.");

        double bedH = Math.Clamp(usableBedHeightMm, 40.0, 2000.0);
        double margin = Math.Clamp(topBottomMarginMm, 2.0, bedH * 0.2);
        double bandH = Math.Max(20.0, bedH - margin * 2.0);
        int regS = Math.Clamp((int)Math.Round((Math.Clamp(registrationPowerPct, 5, 100) / 100.0) * Math.Max(1, maxPwm)), 10, maxPwm);

        var burnSegs = doc.Segments
            .Where(s => s.Kind is SegmentKind.Engrave or SegmentKind.Cut && s.Power01 > 0)
            .ToList();

        int count = Math.Max(1, (int)Math.Ceiling(bounds.Height / bandH));
        var sections = new List<PassThroughSection>(count);

        double regX1 = bounds.MinX + Math.Min(10.0, bounds.Width * 0.15);
        double regX2 = bounds.MaxX - Math.Min(10.0, bounds.Width * 0.15);
        if (Math.Abs(regX2 - regX1) < 5.0) { regX1 = bounds.MinX; regX2 = bounds.MaxX; }

        for (int k = 0; k < count; k++)
        {
            double yMin = bounds.MinY + k * bandH;
            double yMax = (k == count - 1) ? bounds.MaxY + 1e-4 : yMin + bandH;
            double shiftY = margin - yMin;

            var sb = new StringBuilder();
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "; === LaserIA Pass-Through Seção {0}/{1} Y[{2:0.##}..{3:0.##}mm] ===",
                k + 1, count, yMin, Math.Min(yMax, bounds.MaxY)));
            sb.AppendLine("G90");
            sb.AppendLine("G21");
            sb.AppendLine("M5 S0");

            int segCount = 0;
            double curX = double.NaN, curY = double.NaN;
            int curS = -1;
            foreach (var seg in burnSegs)
            {
                if (!ClipSegmentY(seg.X1, seg.Y1, seg.X2, seg.Y2, yMin, yMax, out var x1, out var y1, out var x2, out var y2))
                    continue;

                double sy1 = y1 + shiftY;
                double sy2 = y2 + shiftY;
                int sVal = Math.Clamp((int)Math.Round(seg.Power01 * Math.Max(1, doc.MaxPwmReference)), 1, Math.Max(1, doc.MaxPwmReference));

                bool cont = !double.IsNaN(curX) && Math.Abs(curX - x1) < 0.02 && Math.Abs(curY - sy1) < 0.02 && curS == sVal;
                if (!cont)
                {
                    if (curS >= 0) sb.AppendLine("M5 S0");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", x1, sy1));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} S{1}", seg.Kind == SegmentKind.Cut ? "M3" : "M4", sVal));
                    curS = sVal;
                }
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", x2, sy2));
                curX = x2;
                curY = sy2;
                segCount++;
            }
            if (curS >= 0) sb.AppendLine("M5 S0");

            // Add 2 registration crosshairs at the top edge for aligning the next section after sliding
            var topMarks = new List<(double X, double Y)>();
            var nextMarks = new List<(double X, double Y)>();
            if (k < count - 1)
            {
                double markY = bandH + margin;
                topMarks.Add((Math.Round(regX1, 3), Math.Round(markY, 3)));
                topMarks.Add((Math.Round(regX2, 3), Math.Round(markY, 3)));
                nextMarks.Add((Math.Round(regX1, 3), Math.Round(margin, 3)));
                nextMarks.Add((Math.Round(regX2, 3), Math.Round(margin, 3)));
                sb.AppendLine("; --- Marcas de Registro para Próxima Seção ---");
                sb.AppendLine("F1200");
                foreach (var (mx, my) in topMarks)
                {
                    const double arm = 2.5;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", mx - arm, my));
                    sb.AppendLine($"M3 S{regS}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", mx + arm));
                    sb.AppendLine("M5 S0");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", mx, my - arm));
                    sb.AppendLine($"M3 S{regS}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###}", my + arm));
                    sb.AppendLine("M5 S0");
                }
            }

            sections.Add(new PassThroughSection(k + 1, Math.Round(yMin, 2), Math.Round(Math.Min(yMax, bounds.MaxY), 2), sb.ToString(), segCount, topMarks, nextMarks));
        }

        return new PassThroughSplitResult(count, Math.Round(bandH, 2), sections);
    }

    private static bool ClipSegmentY(
        double x1, double y1, double x2, double y2,
        double minY, double maxY,
        out double cx1, out double cy1, out double cx2, out double cy2)
    {
        cx1 = x1; cy1 = y1; cx2 = x2; cy2 = y2;
        double dy = y2 - y1;
        if (Math.Abs(dy) < 1e-9)
            return y1 >= minY && y1 < maxY;

        double tMin = (minY - y1) / dy;
        double tMax = (maxY - y1) / dy;
        if (tMin > tMax) (tMin, tMax) = (tMax, tMin);
        double t0 = Math.Max(0.0, tMin);
        double t1 = Math.Min(1.0, tMax);
        if (t1 <= t0 + 1e-7) return false;

        cx1 = x1 + (x2 - x1) * t0;
        cy1 = y1 + dy * t0;
        cx2 = x1 + (x2 - x1) * t1;
        cy2 = y1 + dy * t1;
        return true;
    }
}
